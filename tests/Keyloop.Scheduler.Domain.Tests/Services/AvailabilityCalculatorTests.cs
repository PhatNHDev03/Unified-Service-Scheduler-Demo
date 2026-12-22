using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Domain.Services;
using Keyloop.Scheduler.Domain.ValueObjects;
using Shouldly;

namespace Keyloop.Scheduler.Domain.Tests.Services;

public sealed class AvailabilityCalculatorTests
{
    private static readonly Guid TechA = Guid.Parse("a0000000-0000-0000-0000-000000000001");
    private static readonly Guid TechB = Guid.Parse("a0000000-0000-0000-0000-000000000002");
    private static readonly Guid BayA = Guid.Parse("b0000000-0000-0000-0000-000000000001");
    private static readonly Guid BayB = Guid.Parse("b0000000-0000-0000-0000-000000000002");
    private static readonly Guid Other = Guid.Parse("c0000000-0000-0000-0000-000000000001");

    // 08:00-17:00 in UTC+7 = 01:00Z-10:00Z.
    private static readonly TimeSlot Window = new(Utc(1, 0), Utc(10, 0));
    private static readonly DateTimeOffset LongAgo = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset Utc(int hour, int minute) => new(2027, 1, 12, hour, minute, 0, TimeSpan.Zero);

    private static TimeSlot Slot(int startHour, int startMinute, int endHour, int endMinute) =>
        new(Utc(startHour, startMinute), Utc(endHour, endMinute));

    private static Appointment Booking(
        Guid technicianId,
        Guid bayId,
        TimeSlot slot,
        AppointmentStatus status = AppointmentStatus.Confirmed) =>
        new(
            Guid.NewGuid(),
            Other,
            Other,
            Other,
            Other,
            technicianId,
            bayId,
            slot,
            status,
            LongAgo,
            status == AppointmentStatus.Cancelled ? LongAgo.AddDays(1) : null);

    private static IReadOnlyList<TimeSlot> Find(
        TimeSpan duration,
        IReadOnlyCollection<Guid> technicians,
        IReadOnlyCollection<Guid> bays,
        params Appointment[] appointments) =>
        AvailabilityCalculator.FindFreeSlots(Window, duration, LongAgo, technicians, bays, appointments);

    [Fact]
    public void FindFreeSlots_NoAppointments_ReturnsEveryGridStartThatFinishesByClosing()
    {
        var slots = Find(TimeSpan.FromMinutes(30), [TechA], [BayA]);

        slots.Count.ShouldBe(35);
        slots[0].ShouldBe(Slot(1, 0, 1, 30));
        slots[1].Start.ShouldBe(Utc(1, 15));
        slots[^1].ShouldBe(Slot(9, 30, 10, 0));
        slots.Select(s => s.Start).ShouldBe(slots.Select(s => s.Start).Order());
    }

    [Fact]
    public void FindFreeSlots_LongerService_NeverEndsAfterClosing()
    {
        var slots = Find(TimeSpan.FromMinutes(90), [TechA], [BayA]);

        slots[^1].ShouldBe(Slot(8, 30, 10, 0));
        slots.ShouldAllBe(s => s.End <= Window.End);
    }

    [Fact]
    public void FindFreeSlots_ServiceLongerThanOpeningWindow_ReturnsEmpty()
    {
        Find(TimeSpan.FromHours(10), [TechA], [BayA]).ShouldBeEmpty();
    }

    [Fact]
    public void FindFreeSlots_OpeningTimeOffTheGrid_StartsAtNextGridPoint()
    {
        var window = new TimeSlot(Utc(1, 10), Utc(3, 0));

        var slots = AvailabilityCalculator.FindFreeSlots(
            window, TimeSpan.FromMinutes(30), LongAgo, [TechA], [BayA], []);

        slots[0].Start.ShouldBe(Utc(1, 15));
        slots[^1].End.ShouldBe(Utc(3, 0));
    }

    [Fact]
    public void FindFreeSlots_OnlyTechnicianBooked_RemovesOverlappingStartsButKeepsAdjacentOnes()
    {
        var booking = Booking(TechA, BayB, Slot(2, 0, 3, 0));

        var starts = Find(TimeSpan.FromMinutes(60), [TechA], [BayA], booking).Select(s => s.Start).ToList();

        starts.ShouldNotContain(Utc(1, 15)); // 01:15-02:15 overlaps the start of the booking
        starts.ShouldNotContain(Utc(2, 0));
        starts.ShouldNotContain(Utc(2, 45)); // 02:45-03:45 overlaps the end
        starts.ShouldContain(Utc(1, 0)); // 01:00-02:00 ends exactly when the booking starts
        starts.ShouldContain(Utc(3, 0)); // starts exactly when the booking ends
    }

    [Fact]
    public void FindFreeSlots_OnlyBayBooked_RemovesOverlappingStartsEvenWhenTechnicianIsFree()
    {
        var booking = Booking(TechB, BayA, Slot(2, 0, 3, 0));

        var starts = Find(TimeSpan.FromMinutes(60), [TechA], [BayA], booking).Select(s => s.Start).ToList();

        starts.ShouldNotContain(Utc(2, 0));
        starts.ShouldContain(Utc(1, 0));
        starts.ShouldContain(Utc(3, 0));
    }

    [Fact]
    public void FindFreeSlots_OneOfTwoTechniciansBooked_KeepsTheSlot()
    {
        var booking = Booking(TechA, BayB, Slot(2, 0, 3, 0));

        var starts = Find(TimeSpan.FromMinutes(60), [TechA, TechB], [BayA], booking).Select(s => s.Start).ToList();

        starts.ShouldContain(Utc(2, 0));
    }

    [Fact]
    public void FindFreeSlots_OneOfTwoBaysBooked_KeepsTheSlot()
    {
        var booking = Booking(TechB, BayA, Slot(2, 0, 3, 0));

        var starts = Find(TimeSpan.FromMinutes(60), [TechA], [BayA, BayB], booking).Select(s => s.Start).ToList();

        starts.ShouldContain(Utc(2, 0));
    }

    [Fact]
    public void FindFreeSlots_EveryTechnicianBusyOnDifferentBays_RemovesTheSlotWhileBaysAreFree()
    {
        var first = Booking(TechA, BayA, Slot(2, 0, 3, 0));
        var second = Booking(TechB, BayB, Slot(2, 0, 3, 0));

        var starts = Find(TimeSpan.FromMinutes(60), [TechA, TechB], [BayA, BayB, Other], first, second)
            .Select(s => s.Start)
            .ToList();

        starts.ShouldNotContain(Utc(2, 0)); // a third bay is free, but no technician is
        starts.ShouldContain(Utc(3, 0));
    }

    [Fact]
    public void FindFreeSlots_EveryBayBusyWithDifferentTechnicians_RemovesTheSlotWhileTechniciansAreFree()
    {
        var first = Booking(TechA, BayA, Slot(2, 0, 3, 0));
        var second = Booking(TechB, BayB, Slot(2, 0, 3, 0));

        var starts = Find(TimeSpan.FromMinutes(60), [TechA, TechB, Other], [BayA, BayB], first, second)
            .Select(s => s.Start)
            .ToList();

        starts.ShouldNotContain(Utc(2, 0)); // a third technician is free, but no bay is
        starts.ShouldContain(Utc(3, 0));
    }

    [Fact]
    public void FindFreeSlots_CancelledAppointment_DoesNotBlock()
    {
        var cancelled = Booking(TechA, BayA, Slot(2, 0, 3, 0), AppointmentStatus.Cancelled);

        var starts = Find(TimeSpan.FromMinutes(60), [TechA], [BayA], cancelled).Select(s => s.Start).ToList();

        starts.ShouldContain(Utc(2, 0));
    }

    [Fact]
    public void FindFreeSlots_AppointmentOfUnrelatedResources_DoesNotBlock()
    {
        var unrelated = Booking(Other, Other, Slot(2, 0, 3, 0));

        var slots = Find(TimeSpan.FromMinutes(60), [TechA], [BayA], unrelated);

        slots.Count.ShouldBe(Find(TimeSpan.FromMinutes(60), [TechA], [BayA]).Count);
    }

    [Fact]
    public void FindFreeSlots_NowInsideTheDay_RemovesPastAndCurrentStarts()
    {
        var slots = AvailabilityCalculator.FindFreeSlots(
            Window, TimeSpan.FromMinutes(30), Utc(3, 0), [TechA], [BayA], []);

        slots[0].Start.ShouldBe(Utc(3, 15)); // 03:00 itself is "now", not bookable
        slots.ShouldAllBe(s => s.Start > Utc(3, 0));
    }

    [Fact]
    public void FindFreeSlots_NowAfterClosing_ReturnsEmpty()
    {
        var slots = AvailabilityCalculator.FindFreeSlots(
            Window, TimeSpan.FromMinutes(30), Utc(12, 0), [TechA], [BayA], []);

        slots.ShouldBeEmpty();
    }

    [Fact]
    public void FindFreeSlots_NoTechnicians_ReturnsEmpty()
    {
        Find(TimeSpan.FromMinutes(30), [], [BayA]).ShouldBeEmpty();
    }

    [Fact]
    public void FindFreeSlots_NoBays_ReturnsEmpty()
    {
        Find(TimeSpan.FromMinutes(30), [TechA], []).ShouldBeEmpty();
    }

    [Fact]
    public void FindFreeSlots_NonPositiveDuration_Throws()
    {
        Should.Throw<ArgumentOutOfRangeException>(() => Find(TimeSpan.Zero, [TechA], [BayA]));
    }
}
