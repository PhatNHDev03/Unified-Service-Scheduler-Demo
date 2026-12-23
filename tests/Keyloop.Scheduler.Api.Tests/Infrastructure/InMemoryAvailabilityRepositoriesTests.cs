using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Domain.ValueObjects;
using Keyloop.Scheduler.Infrastructure.Mock;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Infrastructure;

public sealed class InMemoryAvailabilityRepositoriesTests
{
    private static readonly Guid Saigon = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid London = Guid.Parse("11111111-1111-1111-1111-111111111112");
    private static readonly Guid General = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid Brake = Guid.Parse("55555555-5555-5555-5555-555555555556");
    private static readonly Guid Created = Guid.Parse("99999999-9999-9999-9999-999999999999");
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static Guid Id(int n) => Guid.Parse($"00000000-0000-0000-0000-{n:D12}");

    private static DateTimeOffset At(int hour, int minute = 0) => new(2027, 1, 12, hour, minute, 0, TimeSpan.Zero);

    private static Dealership Dealership(Guid id) =>
        new(id, "D", "A", "UTC", new TimeOnly(8, 0), new TimeOnly(17, 0), Now);

    private static InMemorySchedulerStore Store(
        IEnumerable<Technician>? technicians = null,
        IEnumerable<ServiceBay>? bays = null,
        IEnumerable<Appointment>? appointments = null) =>
        new([Dealership(Saigon), Dealership(London)], technicians: technicians, serviceBays: bays, appointments: appointments);

    private static Appointment Booking(
        int n,
        Guid dealershipId,
        DateTimeOffset start,
        DateTimeOffset end,
        AppointmentStatus status = AppointmentStatus.Confirmed) =>
        new(Id(n), dealershipId, Created, Created, Created, Id(900), Id(901), new TimeSlot(start, end), status, Now,
            status == AppointmentStatus.Cancelled ? Now.AddDays(1) : null);

    [Fact]
    public async Task ListActiveBySkillAsync_FiltersByDealershipActiveAndSkill_OrderedById()
    {
        var store = Store(technicians:
        [
            new Technician(Id(3), Saigon, "C", [General]),
            new Technician(Id(1), Saigon, "A", [General, Brake]),
            new Technician(Id(2), Saigon, "B", [Brake]),
            new Technician(Id(4), Saigon, "D", [General], isActive: false),
            new Technician(Id(5), London, "E", [General]),
        ]);

        var technicians = await new InMemoryTechnicianRepository(store).ListActiveBySkillAsync(Saigon, General);

        technicians.Select(t => t.Id).ShouldBe([Id(1), Id(3)]);
    }

    [Fact]
    public async Task ListActiveByTypeAsync_FiltersByDealershipActiveAndBayType_OrderedById()
    {
        var store = Store(bays:
        [
            new ServiceBay(Id(2), Saigon, "B2", BayType.General),
            new ServiceBay(Id(1), Saigon, "B1", BayType.General),
            new ServiceBay(Id(3), Saigon, "Lift", BayType.Lift),
            new ServiceBay(Id(4), Saigon, "Off", BayType.General, isActive: false),
            new ServiceBay(Id(5), London, "Other", BayType.General),
        ]);

        var bays = await new InMemoryServiceBayRepository(store).ListActiveByTypeAsync(Saigon, BayType.General);

        bays.Select(b => b.Id).ShouldBe([Id(1), Id(2)]);
    }

    [Fact]
    public async Task ListConfirmedOverlappingAsync_KeepsOnlyConfirmedOverlappingAppointmentsOfTheDealership()
    {
        var window = new TimeSlot(At(1), At(10));
        var store = Store(appointments:
        [
            Booking(1, Saigon, At(4), At(5)),
            Booking(2, Saigon, At(0), At(1)), // ends exactly when the window opens: adjacent
            Booking(3, Saigon, At(10), At(11)), // starts exactly when the window closes: adjacent
            Booking(4, Saigon, At(0, 30), At(1, 30)), // straddles the opening
            Booking(5, Saigon, At(9, 30), At(10, 30)), // straddles the closing
            Booking(6, Saigon, At(5), At(6), AppointmentStatus.Cancelled),
            Booking(7, London, At(4), At(5)),
        ]);

        var appointments = await new InMemoryAppointmentRepository(store).ListConfirmedOverlappingAsync(Saigon, window);

        appointments.Select(a => a.Id).ShouldBe([Id(4), Id(1), Id(5)]); // ordered by start
    }

    [Fact]
    public async Task ListConfirmedForVehicleOverlappingAsync_KeepsOnlyThatVehiclesConfirmedOverlapsAtAnyDealership()
    {
        var vehicle = Id(500);
        Appointment Of(int n, Guid dealership, DateTimeOffset start, DateTimeOffset end, Guid vehicleId,
            AppointmentStatus status = AppointmentStatus.Confirmed) =>
            new(Id(n), dealership, Created, vehicleId, Created, Id(900), Id(901), new TimeSlot(start, end), status, Now,
                status == AppointmentStatus.Cancelled ? Now.AddDays(1) : null);

        var window = new TimeSlot(At(1), At(10));
        var store = Store(appointments:
        [
            Of(1, Saigon, At(4), At(5), vehicle),
            Of(2, London, At(2), At(3), vehicle), // another dealership: still the same vehicle
            Of(3, Saigon, At(0), At(1), vehicle), // adjacent before
            Of(4, Saigon, At(10), At(11), vehicle), // adjacent after
            Of(5, Saigon, At(6), At(7), vehicle, AppointmentStatus.Cancelled),
            Of(6, Saigon, At(4), At(5), Id(501)), // another vehicle
        ]);

        var appointments = await new InMemoryAppointmentRepository(store).ListConfirmedForVehicleOverlappingAsync(vehicle, window);

        appointments.Select(a => a.Id).ShouldBe([Id(2), Id(1)]); // ordered by start
    }

    [Fact]
    public async Task DefaultSeed_SaigonHasFourGeneralServiceTechniciansAndTwoGeneralBays_AndNoAppointments()
    {
        var store = new InMemorySchedulerStore();
        var generalService = Guid.Parse("55555555-5555-5555-5555-555555555555");
        var saigon = Guid.Parse("11111111-1111-1111-1111-111111111111");

        var technicians = await new InMemoryTechnicianRepository(store).ListActiveBySkillAsync(saigon, generalService);
        var bays = await new InMemoryServiceBayRepository(store).ListActiveByTypeAsync(saigon, BayType.General);

        technicians.Count.ShouldBe(4); // three specialists + the General-only technician (spec 011)
        bays.Count.ShouldBe(2);
        store.SnapshotAppointments().ShouldBeEmpty();
    }
}
