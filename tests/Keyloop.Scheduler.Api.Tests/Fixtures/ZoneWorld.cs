using Keyloop.Scheduler.Application.Appointments;
using Keyloop.Scheduler.Application.Availability;
using Keyloop.Scheduler.Application.Telemetry;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Domain.Services;
using Keyloop.Scheduler.Infrastructure.Mock;

namespace Keyloop.Scheduler.Api.Tests.Fixtures;

/// <summary>
/// One dealership in any time zone and with any opening hours, plus 2 technicians, 2 General bays, a 30-minute Oil Change,
/// one customer with 6 vehicles. For the time-zone tests (DST days, quarter-hour offsets, hours inside a clock gap).
/// </summary>
public static class ZoneWorld
{
    public static readonly Guid DealershipId = Guid.Parse("11111111-1111-1111-1111-111111111199");
    public static readonly Guid CustomerId = Guid.Parse("22222222-2222-2222-2222-222222222299");
    public static readonly Guid ServiceTypeId = Guid.Parse("44444444-4444-4444-4444-444444444499");
    public static readonly Guid SkillId = Guid.Parse("55555555-5555-5555-5555-555555555599");
    public static readonly Guid Tech1 = Guid.Parse("66666666-6666-6666-6666-666666666691");
    public static readonly Guid Tech2 = Guid.Parse("66666666-6666-6666-6666-666666666692");
    public static readonly Guid Bay1 = Guid.Parse("77777777-7777-7777-7777-777777777791");
    public static readonly Guid Bay2 = Guid.Parse("77777777-7777-7777-7777-777777777792");
    public static readonly DateTimeOffset Created = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset Now = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static Guid Vehicle(int number) => Guid.Parse($"33333333-3333-3333-3333-3333333333{number:00}");

    public static Dealership DealershipIn(string zone, TimeOnly open, TimeOnly close) =>
        new(DealershipId, "Zone dealership", "1 Street", zone, open, close, Created);

    public static InMemorySchedulerStore Store(Dealership dealership, IEnumerable<Appointment>? appointments = null) =>
        new(
            [dealership],
            [new ServiceType(ServiceTypeId, "Oil Change", 30, SkillId, BayType.General)],
            Enumerable.Range(1, 6).Select(n => new Vehicle(Vehicle(n), CustomerId, $"KLZONE0000000{n:0000}", "Make", "Model", 2020)),
            [new Technician(Tech1, DealershipId, "T1", [SkillId]), new Technician(Tech2, DealershipId, "T2", [SkillId])],
            [new ServiceBay(Bay1, DealershipId, "B1", BayType.General), new ServiceBay(Bay2, DealershipId, "B2", BayType.General)],
            appointments,
            [new Customer(CustomerId, "Mai", "m@example.com", "1")]);

    private static SchedulerTelemetry Telemetry() =>
        new(new System.Diagnostics.Metrics.Meter("unused"), new System.Diagnostics.ActivitySource("unused"));

    private static AvailabilitySearcher Searcher(InMemorySchedulerStore store, FixedClock clock) =>
        new(
            new InMemoryTechnicianRepository(store),
            new InMemoryServiceBayRepository(store),
            new InMemoryAppointmentRepository(store),
            clock);

    public static GetAvailabilityQueryHandler AvailabilityHandler(InMemorySchedulerStore store, DateTimeOffset? now = null) =>
        new(
            new InMemoryDealershipRepository(store),
            new InMemoryServiceTypeRepository(store),
            Searcher(store, new FixedClock(now ?? Now)),
            Telemetry());

    public static BookAppointmentCommandHandler BookingHandler(InMemorySchedulerStore store, DateTimeOffset? now = null)
    {
        var clock = new FixedClock(now ?? Now);
        return new BookAppointmentCommandHandler(
            new InMemoryDealershipRepository(store),
            new InMemoryCustomerRepository(store),
            new InMemoryVehicleRepository(store),
            new InMemoryServiceTypeRepository(store),
            new InMemoryBookingSessionFactory(store),
            Searcher(store, clock),
            new SpecialistLastTechnicianSelectionStrategy(),
            clock,
            Telemetry());
    }

    public static GetAvailabilityQuery Availability(DateOnly date) => new(DealershipId, ServiceTypeId, date);

    public static BookAppointmentCommand Book(DateTimeOffset start, int vehicleNumber = 1) =>
        new(DealershipId, CustomerId, Vehicle(vehicleNumber), ServiceTypeId, start);

    public static DateTimeOffset Utc(int year, int month, int day, int hour, int minute = 0) =>
        new(year, month, day, hour, minute, 0, TimeSpan.Zero);
}
