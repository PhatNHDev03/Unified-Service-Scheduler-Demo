using Keyloop.Scheduler.Api.Tests.Fixtures;
using Keyloop.Scheduler.Application.Abstractions.Booking;
using Keyloop.Scheduler.Application.Appointments;
using Keyloop.Scheduler.Application.Availability;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Domain.Errors;
using Keyloop.Scheduler.Domain.Services;
using Keyloop.Scheduler.Domain.ValueObjects;
using Keyloop.Scheduler.Infrastructure.Mock;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Application.Appointments;

public sealed class BookAppointmentCommandHandlerTests
{
    private static readonly Guid SaigonId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid CustomerId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid OtherCustomerId = Guid.Parse("22222222-2222-2222-2222-222222222223");
    private static readonly Guid VehicleId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid SecondVehicleId = Guid.Parse("33333333-3333-3333-3333-333333333334");
    private static readonly Guid OthersVehicleId = Guid.Parse("33333333-3333-3333-3333-333333333335");
    private static readonly Guid ServiceTypeId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid SkillId = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid Tech1 = Guid.Parse("66666666-6666-6666-6666-666666666661");
    private static readonly Guid Tech2 = Guid.Parse("66666666-6666-6666-6666-666666666662");
    private static readonly Guid Bay1 = Guid.Parse("77777777-7777-7777-7777-777777777701");
    private static readonly Guid Bay2 = Guid.Parse("77777777-7777-7777-7777-777777777702");

    private static readonly DateTimeOffset Created = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

    // 09:00 in Ho Chi Minh City (UTC+7); opening hours are 08:00-17:00 local = 01:00Z-10:00Z.
    private static readonly DateTimeOffset NineAm = Utc(2, 0);

    private static DateTimeOffset Utc(int hour, int minute = 0) => new(2027, 1, 12, hour, minute, 0, TimeSpan.Zero);

    private static Dealership Saigon(bool isActive = true) => new(
        SaigonId, "Saigon", "1 Street", "Asia/Ho_Chi_Minh", new TimeOnly(8, 0), new TimeOnly(17, 0), Created, isActive);

    private static InMemorySchedulerStore Store(
        bool dealershipActive = true,
        IEnumerable<Appointment>? appointments = null,
        IEnumerable<Technician>? technicians = null,
        IEnumerable<ServiceBay>? bays = null) =>
        new(
            [Saigon(dealershipActive)],
            [new ServiceType(ServiceTypeId, "Oil Change", 30, SkillId, BayType.General)],
            [
                new Vehicle(VehicleId, CustomerId, "KLTEST00000000001", "Toyota", "Camry", 2021),
                new Vehicle(SecondVehicleId, CustomerId, "KLTEST00000000002", "Honda", "CR-V", 2019),
                new Vehicle(OthersVehicleId, OtherCustomerId, "KLTEST00000000003", "VinFast", "VF 8", 2023),
            ],
            technicians ?? [new Technician(Tech1, SaigonId, "T1", [SkillId]), new Technician(Tech2, SaigonId, "T2", [SkillId])],
            bays ?? [new ServiceBay(Bay1, SaigonId, "B1", BayType.General), new ServiceBay(Bay2, SaigonId, "B2", BayType.General)],
            appointments,
            [new Customer(CustomerId, "Mai", "m@example.com", "1"), new Customer(OtherCustomerId, "Hung", "h@example.com", "2")]);

    private static BookAppointmentCommandHandler Handler(
        InMemorySchedulerStore store,
        IBookingSessionFactory? sessions = null,
        DateTimeOffset? now = null)
    {
        var clock = new FixedClock(now ?? Now);
        return new BookAppointmentCommandHandler(
            new InMemoryDealershipRepository(store),
            new InMemoryCustomerRepository(store),
            new InMemoryVehicleRepository(store),
            new InMemoryServiceTypeRepository(store),
            sessions ?? new InMemoryBookingSessionFactory(store),
            new AvailabilitySearcher(
                new InMemoryTechnicianRepository(store),
                new InMemoryServiceBayRepository(store),
                new InMemoryAppointmentRepository(store),
                clock),
            new SpecialistLastTechnicianSelectionStrategy(),
            clock,
            new Keyloop.Scheduler.Application.Telemetry.SchedulerTelemetry(new System.Diagnostics.Metrics.Meter("unused"), new System.Diagnostics.ActivitySource("unused")));
    }

    private static BookAppointmentCommand Command(
        DateTimeOffset? start = null,
        Guid? dealershipId = null,
        Guid? customerId = null,
        Guid? vehicleId = null,
        Guid? serviceTypeId = null) =>
        new(
            dealershipId ?? SaigonId,
            customerId ?? CustomerId,
            vehicleId ?? VehicleId,
            serviceTypeId ?? ServiceTypeId,
            start ?? NineAm);

    private static Appointment Existing(Guid technicianId, Guid bayId, DateTimeOffset start, int minutes = 30, Guid? vehicleId = null) =>
        new(Guid.NewGuid(), SaigonId, OtherCustomerId, vehicleId ?? Guid.NewGuid(), ServiceTypeId, technicianId, bayId,
            new TimeSlot(start, start.AddMinutes(minutes)), AppointmentStatus.Confirmed, Created);

    [Fact]
    public async Task HandleAsync_ValidRequest_StoresAConfirmedAppointmentWithCalculatedEnd()
    {
        var store = Store();

        var result = await Handler(store).HandleAsync(Command());

        result.IsSuccess.ShouldBeTrue();
        var dto = result.Value;
        dto.Id.ShouldNotBe(Guid.Empty);
        dto.DealershipId.ShouldBe(SaigonId);
        dto.CustomerId.ShouldBe(CustomerId);
        dto.VehicleId.ShouldBe(VehicleId);
        dto.ServiceTypeId.ShouldBe(ServiceTypeId);
        dto.StartUtc.ShouldBe(NineAm);
        dto.EndUtc.ShouldBe(NineAm.AddMinutes(30));
        dto.Status.ShouldBe(AppointmentStatus.Confirmed);
        dto.CreatedAtUtc.ShouldBe(Now);

        var stored = store.SnapshotAppointments().ShouldHaveSingleItem();
        stored.Id.ShouldBe(dto.Id);
        stored.Slot.ShouldBe(new TimeSlot(NineAm, NineAm.AddMinutes(30)));
    }

    [Fact]
    public async Task HandleAsync_TwoFreeTechniciansAndBays_PicksLowestIdsWhenLoadIsEqual()
    {
        var result = await Handler(Store()).HandleAsync(Command());

        result.Value.TechnicianId.ShouldBe(Tech1);
        result.Value.ServiceBayId.ShouldBe(Bay1);
    }

    [Fact]
    public async Task HandleAsync_FirstTechnicianAlreadyHasAJobEarlierThatDay_PicksTheLessLoadedTechnician()
    {
        var store = Store(appointments: [Existing(Tech1, Bay2, Utc(4))]);

        var result = await Handler(store).HandleAsync(Command());

        result.Value.TechnicianId.ShouldBe(Tech2);
    }

    [Fact]
    public async Task HandleAsync_DailyLoadIsCountedOnTheDealershipLocalDay_NotTheUtcDay()
    {
        // 18:00Z on 11 Jan is 01:00 on 12 Jan in UTC+7: same local day as the new booking, different UTC day.
        var store = Store(appointments: [Existing(Tech1, Bay2, new DateTimeOffset(2027, 1, 11, 18, 0, 0, TimeSpan.Zero))]);

        var result = await Handler(store).HandleAsync(Command());

        result.Value.TechnicianId.ShouldBe(Tech2);
    }

    [Fact]
    public async Task HandleAsync_BusyBaysAreSkipped_UsesTheFirstFreeBay()
    {
        var store = Store(appointments: [Existing(Guid.NewGuid(), Bay1, NineAm)]);

        var result = await Handler(store).HandleAsync(Command());

        result.Value.ServiceBayId.ShouldBe(Bay2);
    }

    [Fact]
    public async Task HandleAsync_BackToBackWithAnExistingAppointment_IsAccepted()
    {
        var store = Store(
            technicians: [new Technician(Tech1, SaigonId, "T1", [SkillId])],
            bays: [new ServiceBay(Bay1, SaigonId, "B1", BayType.General)],
            appointments: [Existing(Tech1, Bay1, Utc(1, 30))]); // 01:30-02:00 ends exactly when 02:00 starts

        var result = await Handler(store).HandleAsync(Command());

        result.IsSuccess.ShouldBeTrue();
    }

    [Theory]
    [InlineData("dealership")]
    [InlineData("customer")]
    [InlineData("vehicle")]
    [InlineData("serviceType")]
    public async Task HandleAsync_UnknownReference_ReturnsNotFound(string unknown)
    {
        var command = unknown switch
        {
            "dealership" => Command(dealershipId: Guid.NewGuid()),
            "customer" => Command(customerId: Guid.NewGuid()),
            "vehicle" => Command(vehicleId: Guid.NewGuid()),
            _ => Command(serviceTypeId: Guid.NewGuid()),
        };
        var expected = unknown switch
        {
            "dealership" => BookingErrors.DealershipNotFound,
            "customer" => BookingErrors.CustomerNotFound,
            "vehicle" => BookingErrors.VehicleNotFound,
            _ => BookingErrors.ServiceTypeNotFound,
        };

        var result = await Handler(Store()).HandleAsync(command);

        result.IsSuccess.ShouldBeFalse();
        result.Error.ShouldBe(expected);
        result.Error!.Kind.ShouldBe(ErrorKind.NotFound);
    }

    [Fact]
    public async Task HandleAsync_StartInThePast_ReturnsValidationError()
    {
        var result = await Handler(Store(), now: Utc(3)).HandleAsync(Command());

        result.Error.ShouldBe(BookingErrors.StartInPast);
    }

    [Fact]
    public async Task HandleAsync_StartEqualToNow_ReturnsValidationError()
    {
        var result = await Handler(Store(), now: NineAm).HandleAsync(Command());

        result.Error.ShouldBe(BookingErrors.StartInPast);
    }

    [Theory]
    [InlineData(9999, 12, 31, 2)] // found by the black-box run: local-day maths overflowed DateOnly and became a 500
    [InlineData(9999, 12, 31, 20)]
    [InlineData(2101, 1, 1, 2)]
    public async Task HandleAsync_StartBeyondTheSupportedHorizon_ReturnsValidationErrorInsteadOfThrowing(
        int year, int month, int day, int hour)
    {
        var result = await Handler(Store()).HandleAsync(
            Command(start: new DateTimeOffset(year, month, day, hour, 0, 0, TimeSpan.Zero)));

        result.Error.ShouldBe(BookingErrors.StartOutOfRange);
    }

    [Fact]
    public async Task HandleAsync_StartAtTheLastSupportedInstant_IsNotRejectedAsOutOfRange()
    {
        var result = await Handler(Store()).HandleAsync(
            Command(start: new DateTimeOffset(2099, 12, 31, 2, 0, 0, TimeSpan.Zero)));

        result.Error.ShouldNotBe(BookingErrors.StartOutOfRange);
    }


    [Fact]
    public async Task HandleAsync_StartOffTheFifteenMinuteGrid_ReturnsValidationError()
    {
        var result = await Handler(Store()).HandleAsync(Command(start: Utc(2, 10)));

        result.Error.ShouldBe(BookingErrors.StartOffGrid);
    }

    [Theory]
    [InlineData(0, 45)] // 07:45 local, before opening
    [InlineData(9, 45)] // 16:45 local + 30 min ends 17:15, after closing
    [InlineData(10, 0)] // 17:00 local, already closed
    [InlineData(17, 0)] // midnight local
    public async Task HandleAsync_OutsideOpeningHours_ReturnsValidationError(int hour, int minute)
    {
        var result = await Handler(Store()).HandleAsync(Command(start: Utc(hour, minute)));

        result.Error.ShouldBe(BookingErrors.OutsideOpeningHours);
    }

    [Theory]
    [InlineData(1, 0)] // exactly at opening
    [InlineData(9, 30)] // 16:30 local + 30 min ends exactly at closing
    public async Task HandleAsync_ExactlyAtOpeningOrEndingExactlyAtClosing_IsAccepted(int hour, int minute)
    {
        var result = await Handler(Store()).HandleAsync(Command(start: Utc(hour, minute)));

        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task HandleAsync_VehicleOfAnotherCustomer_ReturnsValidationError()
    {
        var result = await Handler(Store()).HandleAsync(Command(vehicleId: OthersVehicleId));

        result.Error.ShouldBe(BookingErrors.VehicleNotOwned);
        result.Error!.Kind.ShouldBe(ErrorKind.Validation);
    }

    [Fact]
    public async Task HandleAsync_InactiveDealership_ReturnsValidationError()
    {
        var result = await Handler(Store(dealershipActive: false)).HandleAsync(Command());

        result.Error.ShouldBe(BookingErrors.DealershipInactive);
    }

    [Fact]
    public async Task HandleAsync_AllTechniciansBusy_ReturnsConflictWithNearestSuggestions()
    {
        var store = Store(appointments: [Existing(Tech1, Bay1, NineAm), Existing(Tech2, Bay2, NineAm)]);

        var result = await Handler(store).HandleAsync(Command());

        var conflict = result.Error.ShouldBeOfType<SlotConflictError>();
        conflict.Code.ShouldBe("no_resources_available");
        conflict.Kind.ShouldBe(ErrorKind.Conflict);
        conflict.SuggestedSlots.Select(s => s.StartUtc).ShouldBe([Utc(1, 30), Utc(2, 30), Utc(1, 15)]);
        store.SnapshotAppointments().Count.ShouldBe(2);
    }

    [Fact]
    public async Task HandleAsync_SuggestionsSkipSlotsThatOverlapTheRequestingVehiclesOwnAppointments()
    {
        // 09:00 is full for both technicians. The vehicle itself is booked 09:30-10:00 (local), with Tech1/Bay1.
        // Tech2 and Bay2 are free then, so without the vehicle check 09:30, 09:45 would be offered and refused later.
        var vehicleBusy = Existing(Tech1, Bay1, Utc(2, 30), vehicleId: VehicleId);
        var store = Store(appointments:
        [
            Existing(Tech1, Bay1, NineAm), Existing(Tech2, Bay2, NineAm), vehicleBusy,
        ]);

        var result = await Handler(store).HandleAsync(Command());

        var suggestions = result.Error.ShouldBeOfType<SlotConflictError>().SuggestedSlots;
        suggestions.Count.ShouldBe(3);
        suggestions.ShouldAllBe(s => s.EndUtc <= vehicleBusy.Slot.Start || s.StartUtc >= vehicleBusy.Slot.End);
        suggestions.Select(s => s.StartUtc).ShouldBe([Utc(1, 30), Utc(1, 15), Utc(1, 0)]);
    }

    [Fact]
    public async Task HandleAsync_AllBaysBusyButTechniciansFree_ReturnsConflict()
    {
        var store = Store(appointments: [Existing(Guid.NewGuid(), Bay1, NineAm), Existing(Guid.NewGuid(), Bay2, NineAm)]);

        var result = await Handler(store).HandleAsync(Command());

        result.Error.ShouldBeOfType<SlotConflictError>().Code.ShouldBe("no_resources_available");
    }

    [Fact]
    public async Task HandleAsync_SuggestionsNeverOverlapTheBusyTimeAndAreAtMostThree()
    {
        var store = Store(appointments: [Existing(Tech1, Bay1, NineAm, 120), Existing(Tech2, Bay2, NineAm, 120)]);

        var result = await Handler(store).HandleAsync(Command());

        var suggestions = result.Error.ShouldBeOfType<SlotConflictError>().SuggestedSlots;
        suggestions.Count.ShouldBe(3);
        suggestions.ShouldAllBe(s => s.EndUtc <= NineAm || s.StartUtc >= NineAm.AddMinutes(120));
    }

    [Fact]
    public async Task HandleAsync_VehicleAlreadyBookedAtThatTime_ReturnsConflictEvenWithFreeResources()
    {
        var store = Store(appointments: [Existing(Tech2, Bay2, Utc(1, 45), vehicleId: VehicleId)]); // overlaps 02:00-02:30

        var result = await Handler(store).HandleAsync(Command());

        result.Error.ShouldBe(BookingErrors.VehicleAlreadyBooked);
        store.SnapshotAppointments().Count.ShouldBe(1);
    }

    [Fact]
    public async Task HandleAsync_LosesTheRaceOnce_RetriesWithFreshDataAndUsesTheOtherTechnician()
    {
        var store = Store();
        var sessions = new LosingRaceBookingSessionFactory(
            new InMemoryBookingSessionFactory(store), store, losses: 1, BookingConstraints.Technician, rivalTakesResources: true);

        var result = await Handler(store, sessions).HandleAsync(Command());

        result.IsSuccess.ShouldBeTrue();
        result.Value.TechnicianId.ShouldBe(Tech2);
        result.Value.ServiceBayId.ShouldBe(Bay2);
        sessions.SessionsBegun.ShouldBe(2);
        store.SnapshotAppointments().Count.ShouldBe(2); // the rival and ours
    }

    [Fact]
    public async Task HandleAsync_LosesEveryAttempt_GivesUpAfterThreeWithAConflict()
    {
        var store = Store();
        var sessions = new LosingRaceBookingSessionFactory(
            new InMemoryBookingSessionFactory(store), store, losses: 10, constraint: null);

        var result = await Handler(store, sessions).HandleAsync(Command());

        var conflict = result.Error.ShouldBeOfType<SlotConflictError>();
        conflict.Code.ShouldBe("booking_contention");
        sessions.SessionsBegun.ShouldBe(3);
        store.SnapshotAppointments().ShouldBeEmpty();
    }

    [Fact]
    public async Task HandleAsync_VehicleConstraintFiresAtCommit_StopsImmediately()
    {
        var store = Store();
        var sessions = new LosingRaceBookingSessionFactory(
            new InMemoryBookingSessionFactory(store), store, losses: 10, BookingConstraints.Vehicle);

        var result = await Handler(store, sessions).HandleAsync(Command());

        result.Error.ShouldBe(BookingErrors.VehicleAlreadyBooked);
        sessions.SessionsBegun.ShouldBe(1);
    }

    [Fact]
    public async Task HandleAsync_TechnicianWithoutTheSkill_IsNeverChosen()
    {
        var wrongSkill = Guid.Parse("55555555-5555-5555-5555-555555555556");
        var store = Store(technicians:
        [
            new Technician(Tech1, SaigonId, "Unskilled", [wrongSkill]),
            new Technician(Tech2, SaigonId, "Skilled", [SkillId]),
        ]);

        var result = await Handler(store).HandleAsync(Command());

        result.Value.TechnicianId.ShouldBe(Tech2);
    }
}
