using Keyloop.Scheduler.Domain.ValueObjects;
using Shouldly;

namespace Keyloop.Scheduler.Domain.Tests.ValueObjects;

public sealed class TimeSlotTests
{
    private static readonly DateTimeOffset T0900 = new(2027, 1, 12, 9, 0, 0, TimeSpan.Zero);

    private static TimeSlot Slot(int startMinute, int endMinute) =>
        new(T0900.AddMinutes(startMinute), T0900.AddMinutes(endMinute));

    [Theory]
    [InlineData(0, 60, 30, 90)] // partial overlap
    [InlineData(0, 120, 30, 90)] // other contained in first
    [InlineData(30, 90, 0, 120)] // first contained in other
    [InlineData(0, 60, 0, 60)] // identical
    public void Overlaps_SharedTime_ReturnsTrueBothWays(int aStart, int aEnd, int bStart, int bEnd)
    {
        var a = Slot(aStart, aEnd);
        var b = Slot(bStart, bEnd);

        a.Overlaps(b).ShouldBeTrue();
        b.Overlaps(a).ShouldBeTrue();
    }

    [Fact]
    public void Overlaps_AdjacentSlots_ReturnsFalse()
    {
        var first = Slot(0, 60);
        var second = Slot(60, 120);

        first.Overlaps(second).ShouldBeFalse();
        second.Overlaps(first).ShouldBeFalse();
    }

    [Fact]
    public void Overlaps_DisjointSlots_ReturnsFalse()
    {
        Slot(0, 30).Overlaps(Slot(45, 90)).ShouldBeFalse();
    }

    [Theory]
    [InlineData(60, 60)] // zero length
    [InlineData(60, 30)] // end before start
    public void Constructor_EndNotAfterStart_Throws(int startMinute, int endMinute)
    {
        Should.Throw<ArgumentException>(() => Slot(startMinute, endMinute));
    }

    [Fact]
    public void Constructor_NonUtcOffsets_AreNormalisedToUtc()
    {
        var start = new DateTimeOffset(2027, 1, 12, 16, 0, 0, TimeSpan.FromHours(7)); // 09:00Z
        var end = start.AddMinutes(30);

        var slot = new TimeSlot(start, end);

        slot.Start.ShouldBe(T0900);
        slot.Start.Offset.ShouldBe(TimeSpan.Zero);
        slot.End.Offset.ShouldBe(TimeSpan.Zero);
    }

    [Fact]
    public void Overlaps_SameInstantDifferentOffsets_StillDetected()
    {
        var utc = Slot(0, 60);
        var local = new TimeSlot(
            new DateTimeOffset(2027, 1, 12, 16, 30, 0, TimeSpan.FromHours(7)), // 09:30Z
            new DateTimeOffset(2027, 1, 12, 17, 30, 0, TimeSpan.FromHours(7)));

        utc.Overlaps(local).ShouldBeTrue();
    }
}
