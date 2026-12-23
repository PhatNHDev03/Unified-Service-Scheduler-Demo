using Keyloop.Scheduler.Application.Appointments;
using Keyloop.Scheduler.Application.Telemetry;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Domain.Errors;
using Keyloop.Scheduler.Domain.ValueObjects;
using Keyloop.Scheduler.Infrastructure.Mock;
using Shouldly;
using static Keyloop.Scheduler.Api.Tests.Fixtures.BookingWorld;

namespace Keyloop.Scheduler.Api.Tests.Application.Appointments;

/// <summary>
/// Audit 001-5. A request with SEVERAL faults gets exactly one answer: the first failing check wins. The order is
/// (spec 001 "Precedence"): idempotency-key format, then 404s (dealership, customer, vehicle, service type), then
/// <c>start_out_of_range</c>, <c>start_in_past</c>, <c>start_off_grid</c>, <c>outside_opening_hours</c>, <c>vehicle_not_owned</c>,
/// <c>dealership_inactive</c>, and only then the store checks: <c>vehicle_already_booked</c> before <c>no_resources_available</c>.
/// Each test combines two faults, so swapping those two checks in the handler turns it red.
/// </summary>
public sealed class BookAppointmentValidationPrecedenceTests
{
    private static readonly DateTimeOffset AfterTheDay = new(2027, 1, 13, 0, 0, 0, TimeSpan.Zero);

    private static SchedulerTelemetry Telemetry() =>
        new(new System.Diagnostics.Metrics.Meter("unused"), new System.Diagnostics.ActivitySource("unused"));

    private static InMemorySchedulerStore Store(bool dealershipActive = true, IEnumerable<Appointment>? appointments = null) =>
        new(
            [new Dealership(SaigonId, "Saigon", "1 Street", "Asia/Ho_Chi_Minh", new TimeOnly(8, 0), new TimeOnly(17, 0), Created, dealershipActive)],
            [new ServiceType(OilChange, "Oil Change", 30, SkillId, BayType.General)],
            [new Vehicle(Camry, Customer1, "KLTEST00000000001", "Toyota", "Camry", 2021)],
            [new Technician(Tech1, SaigonId, "T1", [SkillId]), new Technician(Tech2, SaigonId, "T2", [SkillId])],
            [new ServiceBay(Bay1, SaigonId, "B1", BayType.General), new ServiceBay(Bay2, SaigonId, "B2", BayType.General)],
            appointments,
            [new Customer(Customer1, "Mai", "m@example.com", "1"), new Customer(Customer2, "Hung", "h@example.com", "2")]);

    private static async Task Expect(
        BookAppointmentCommand command,
        DomainError expected,
        InMemorySchedulerStore? store = null,
        DateTimeOffset? now = null)
    {
        var result = await Handler(store ?? Store(), Telemetry(), now: now).HandleAsync(command);

        result.IsSuccess.ShouldBeFalse();
        result.Error.ShouldBe(expected);
    }

    private static DateTimeOffset Utc(int hour, int minute = 0) => new(2027, 1, 12, hour, minute, 0, TimeSpan.Zero);

    private static BookAppointmentCommand With(
        Guid? dealership = null, Guid? customer = null, Guid? vehicle = null, Guid? serviceType = null,
        DateTimeOffset? start = null, string? key = null) =>
        new(dealership ?? SaigonId, customer ?? Customer1, vehicle ?? Camry, serviceType ?? OilChange, start ?? NineAm, key);

    private static Appointment Existing(Guid technician, Guid bay, Guid vehicle) =>
        new(Guid.NewGuid(), SaigonId, Customer2, vehicle, OilChange, technician, bay,
            new TimeSlot(NineAm, NineAm.AddMinutes(30)), AppointmentStatus.Confirmed, Created);

    [Fact]
    public Task HandleAsync_BadKeyAndUnknownDealership_AnswersTheKeyFirst() =>
        Expect(With(dealership: Guid.NewGuid(), key: ""), BookingErrors.InvalidIdempotencyKey);

    [Fact]
    public Task HandleAsync_UnknownDealershipAndUnknownCustomer_AnswersTheDealership() =>
        Expect(With(dealership: Guid.NewGuid(), customer: Guid.NewGuid()), BookingErrors.DealershipNotFound);

    [Fact]
    public Task HandleAsync_UnknownCustomerAndUnknownVehicle_AnswersTheCustomer() =>
        Expect(With(customer: Guid.NewGuid(), vehicle: Guid.NewGuid()), BookingErrors.CustomerNotFound);

    [Fact]
    public Task HandleAsync_UnknownVehicleAndUnknownServiceType_AnswersTheVehicle() =>
        Expect(With(vehicle: Guid.NewGuid(), serviceType: Guid.NewGuid()), BookingErrors.VehicleNotFound);

    [Fact]
    public Task HandleAsync_UnknownVehicleAndStartInThePast_Answers404NotTheTimeError() =>
        Expect(With(vehicle: Guid.NewGuid()), BookingErrors.VehicleNotFound, now: AfterTheDay);

    [Fact]
    public Task HandleAsync_UnknownServiceTypeAndStartOffTheGrid_Answers404NotTheTimeError() =>
        Expect(With(serviceType: Guid.NewGuid(), start: Utc(2, 10)), BookingErrors.ServiceTypeNotFound);

    [Fact]
    public Task HandleAsync_StartBeyondTheHorizonAndOffTheGrid_AnswersOutOfRange() =>
        Expect(With(start: new DateTimeOffset(2101, 1, 1, 2, 10, 0, TimeSpan.Zero)), BookingErrors.StartOutOfRange);

    [Fact]
    public Task HandleAsync_StartInThePastAndOffTheGrid_AnswersInThePast() =>
        Expect(With(start: Utc(2, 10)), BookingErrors.StartInPast, now: AfterTheDay);

    [Fact]
    public Task HandleAsync_StartOffTheGridAndOutsideOpeningHours_AnswersOffTheGrid() =>
        Expect(With(start: Utc(0, 10)), BookingErrors.StartOffGrid); // 07:10 local: before opening and not on the grid

    [Fact]
    public Task HandleAsync_StartInThePastAndOutsideOpeningHours_AnswersInThePast() =>
        Expect(With(start: Utc(0)), BookingErrors.StartInPast, now: AfterTheDay);

    [Fact]
    public Task HandleAsync_OutsideOpeningHoursAndVehicleOfAnotherCustomer_AnswersOutsideOpeningHours() =>
        Expect(With(customer: Customer2, start: Utc(0)), BookingErrors.OutsideOpeningHours); // Camry belongs to Customer1

    [Fact]
    public Task HandleAsync_VehicleOfAnotherCustomerAndInactiveDealership_AnswersNotOwned() =>
        Expect(With(customer: Customer2), BookingErrors.VehicleNotOwned, Store(dealershipActive: false));

    [Fact]
    public Task HandleAsync_InactiveDealershipAndBusyVehicle_AnswersInactive() =>
        Expect(With(), BookingErrors.DealershipInactive, Store(dealershipActive: false, [Existing(Tech1, Bay1, Camry)]));

    [Fact]
    public Task HandleAsync_BusyVehicleAndNoFreeTechnician_AnswersVehicleAlreadyBooked() =>
        // Camry is busy at 09:00 (with Tech1 and Bay1) and Tech2 is busy then too: no technician is free either.
        Expect(
            With(),
            BookingErrors.VehicleAlreadyBooked,
            Store(appointments: [Existing(Tech1, Bay1, Camry), Existing(Tech2, Bay2, Guid.NewGuid())]));
}
