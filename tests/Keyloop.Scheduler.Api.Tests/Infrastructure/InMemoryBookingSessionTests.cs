using Keyloop.Scheduler.Application.Abstractions.Booking;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Domain.ValueObjects;
using Keyloop.Scheduler.Infrastructure.Mock;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Infrastructure;

/// <summary>The in-memory store must reject exactly what the PostgreSQL exclusion constraints reject.</summary>
public sealed class InMemoryBookingSessionTests
{
    private static readonly Guid Dealership = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Skill = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid TechA = Guid.Parse("66666666-6666-6666-6666-666666666661");
    private static readonly Guid TechB = Guid.Parse("66666666-6666-6666-6666-666666666662");
    private static readonly Guid BayA = Guid.Parse("77777777-7777-7777-7777-777777777701");
    private static readonly Guid BayB = Guid.Parse("77777777-7777-7777-7777-777777777702");
    private static readonly DateTimeOffset Created = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset At(int hour, int minute = 0) => new(2027, 1, 12, hour, minute, 0, TimeSpan.Zero);

    private static TimeSlot Slot(int startHour, int startMinute, int endHour, int endMinute) =>
        new(At(startHour, startMinute), At(endHour, endMinute));

    private static Appointment Booking(
        Guid technician,
        Guid bay,
        Guid vehicle,
        TimeSlot slot,
        AppointmentStatus status = AppointmentStatus.Confirmed) =>
        new(Guid.NewGuid(), Dealership, Guid.NewGuid(), vehicle, Guid.NewGuid(), technician, bay, slot, status, Created,
            status == AppointmentStatus.Cancelled ? Created.AddDays(1) : null);

    private static InMemorySchedulerStore Store(params Appointment[] appointments) =>
        new(
            [new Dealership(Dealership, "D", "A", "UTC", new TimeOnly(8, 0), new TimeOnly(17, 0), Created)],
            technicians:
            [
                new Technician(TechA, Dealership, "A", [Skill]),
                new Technician(TechB, Dealership, "B", [Skill]),
            ],
            serviceBays:
            [
                new ServiceBay(BayA, Dealership, "A", BayType.General),
                new ServiceBay(BayB, Dealership, "B", BayType.General),
            ],
            appointments: appointments);

    private static async Task Commit(InMemorySchedulerStore store, Appointment appointment)
    {
        await using var session = new InMemoryBookingSession(store);
        session.Add(appointment);
        await session.CommitAsync();
    }

    [Theory]
    [InlineData("technician")]
    [InlineData("bay")]
    [InlineData("vehicle")]
    public async Task CommitAsync_OverlapOnOneResource_ThrowsTheMatchingConstraint(string shared)
    {
        var vehicle = Guid.NewGuid();
        var store = Store(Booking(TechA, BayA, vehicle, Slot(2, 0, 3, 0)));
        var clash = Booking(
            shared == "technician" ? TechA : TechB,
            shared == "bay" ? BayA : BayB,
            shared == "vehicle" ? vehicle : Guid.NewGuid(),
            Slot(2, 30, 3, 30));

        var thrown = await Should.ThrowAsync<BookingConflictException>(() => Commit(store, clash));

        thrown.Constraint.ShouldBe(shared switch
        {
            "technician" => BookingConstraints.Technician,
            "bay" => BookingConstraints.Bay,
            _ => BookingConstraints.Vehicle,
        });
        store.SnapshotAppointments().Count.ShouldBe(1);
    }

    [Fact]
    public async Task CommitAsync_AdjacentAppointment_IsAccepted()
    {
        var vehicle = Guid.NewGuid();
        var store = Store(Booking(TechA, BayA, vehicle, Slot(2, 0, 3, 0)));

        await Commit(store, Booking(TechA, BayA, vehicle, Slot(3, 0, 4, 0)));

        store.SnapshotAppointments().Count.ShouldBe(2);
    }

    [Fact]
    public async Task CommitAsync_OverCancelledAppointment_IsAccepted()
    {
        var vehicle = Guid.NewGuid();
        var store = Store(Booking(TechA, BayA, vehicle, Slot(2, 0, 3, 0), AppointmentStatus.Cancelled));

        await Commit(store, Booking(TechA, BayA, vehicle, Slot(2, 0, 3, 0)));

        store.SnapshotAppointments().Count.ShouldBe(2);
    }

    [Fact]
    public async Task CommitAsync_FiftyParallelCommitsForTheSameTechnicianAndSlot_ExactlyOneWins()
    {
        var store = Store();
        var slot = Slot(2, 0, 3, 0);

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => Task.Run(async () =>
        {
            try
            {
                await Commit(store, Booking(TechA, Guid.NewGuid(), Guid.NewGuid(), slot));
                return true;
            }
            catch (BookingConflictException)
            {
                return false;
            }
        })));

        outcomes.Count(won => won).ShouldBe(1);
        store.SnapshotAppointments().Count.ShouldBe(1);
    }

    [Fact]
    public async Task ListFreeTechniciansAsync_ReportsTheDailyCountAndSkipsBusyTechnicians()
    {
        var store = Store(
            Booking(TechA, BayA, Guid.NewGuid(), Slot(4, 0, 5, 0)),
            Booking(TechB, BayB, Guid.NewGuid(), Slot(2, 0, 3, 0)));
        await using var session = new InMemoryBookingSession(store);

        var free = await session.ListFreeTechniciansAsync(
            Dealership, Skill, Slot(2, 0, 2, 30), Slot(0, 0, 23, 59));

        free.ShouldHaveSingleItem().ShouldBe(new(TechA, 1, 1)); // TechB is busy at 02:00; TechA has one job that day and one skill
    }

    [Fact]
    public async Task ListFreeTechniciansAsync_ReportsHowManySkillsEachTechnicianHolds()
    {
        var otherSkill = Guid.Parse("55555555-5555-5555-5555-555555555556");
        var specialist = Guid.Parse("66666666-6666-6666-6666-666666666663");
        var store = new InMemorySchedulerStore(
            [new Dealership(Dealership, "D", "A", "UTC", new TimeOnly(8, 0), new TimeOnly(17, 0), Created)],
            technicians:
            [
                new Technician(TechA, Dealership, "General only", [Skill]),
                new Technician(specialist, Dealership, "Specialist", [Skill, otherSkill]),
            ]);
        await using var session = new InMemoryBookingSession(store);

        var free = await session.ListFreeTechniciansAsync(
            Dealership, Skill, Slot(2, 0, 2, 30), Slot(0, 0, 23, 59));

        free.Select(c => (c.TechnicianId, c.SkillCount)).ShouldBe([(TechA, 1), (specialist, 2)]);
    }

    [Fact]
    public async Task ListFreeBayIdsAsync_SkipsBusyBaysAndOrdersById()
    {
        var store = Store(Booking(TechA, BayA, Guid.NewGuid(), Slot(2, 0, 3, 0)));
        await using var session = new InMemoryBookingSession(store);

        var free = await session.ListFreeBayIdsAsync(Dealership, BayType.General, Slot(2, 30, 3, 30));
        var allFree = await session.ListFreeBayIdsAsync(Dealership, BayType.General, Slot(3, 0, 4, 0));

        free.ShouldBe([BayB]);
        allFree.ShouldBe([BayA, BayB]);
    }
}
