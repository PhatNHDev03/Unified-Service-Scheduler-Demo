using Keyloop.Scheduler.Application.Abstractions.Booking;
using Keyloop.Scheduler.Application.Appointments;
using Keyloop.Scheduler.Application.Availability;
using Keyloop.Scheduler.Application.Telemetry;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Domain.Services;
using Keyloop.Scheduler.Infrastructure.Mock;

namespace Keyloop.Scheduler.Api.Tests.Fixtures;

/// <summary>One Saigon dealership: 2 technicians, 2 General bays, a 30-minute Oil Change, 3 vehicles of 2 customers.</summary>
public static class BookingWorld
{
    public static readonly Guid SaigonId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid Customer1 = Guid.Parse("22222222-2222-2222-2222-222222222222");
    public static readonly Guid Customer2 = Guid.Parse("22222222-2222-2222-2222-222222222223");
    public static readonly Guid Camry = Guid.Parse("33333333-3333-3333-3333-333333333333");
    public static readonly Guid CrV = Guid.Parse("33333333-3333-3333-3333-333333333334");
    public static readonly Guid OilChange = Guid.Parse("44444444-4444-4444-4444-444444444444");
    public static readonly Guid SkillId = Guid.Parse("55555555-5555-5555-5555-555555555555");
    public static readonly Guid Tech1 = Guid.Parse("66666666-6666-6666-6666-666666666661");
    public static readonly Guid Tech2 = Guid.Parse("66666666-6666-6666-6666-666666666662");
    public static readonly Guid Bay1 = Guid.Parse("77777777-7777-7777-7777-777777777701");
    public static readonly Guid Bay2 = Guid.Parse("77777777-7777-7777-7777-777777777702");
    public static readonly DateTimeOffset Created = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset Now = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>09:00 in Ho Chi Minh City on 12 Jan 2027.</summary>
    public static readonly DateTimeOffset NineAm = new(2027, 1, 12, 2, 0, 0, TimeSpan.Zero);

    public static InMemorySchedulerStore Store(IEnumerable<Appointment>? appointments = null) =>
        new(
            [new Dealership(SaigonId, "Saigon", "1 Street", "Asia/Ho_Chi_Minh", new TimeOnly(8, 0), new TimeOnly(17, 0), Created)],
            [new ServiceType(OilChange, "Oil Change", 30, SkillId, BayType.General)],
            [
                new Vehicle(Camry, Customer1, "KLTEST00000000001", "Toyota", "Camry", 2021),
                new Vehicle(CrV, Customer1, "KLTEST00000000002", "Honda", "CR-V", 2019),
            ],
            [new Technician(Tech1, SaigonId, "T1", [SkillId]), new Technician(Tech2, SaigonId, "T2", [SkillId])],
            [new ServiceBay(Bay1, SaigonId, "B1", BayType.General), new ServiceBay(Bay2, SaigonId, "B2", BayType.General)],
            appointments,
            [new Customer(Customer1, "Mai", "m@example.com", "1"), new Customer(Customer2, "Hung", "h@example.com", "2")]);

    public static BookAppointmentCommandHandler Handler(
        InMemorySchedulerStore store,
        SchedulerTelemetry telemetry,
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
            telemetry);
    }

    public static BookAppointmentCommand Command(
        string? key = null, Guid? vehicle = null, DateTimeOffset? start = null, Guid? customer = null) =>
        new(SaigonId, customer ?? Customer1, vehicle ?? Camry, OilChange, start ?? NineAm, key);
}
