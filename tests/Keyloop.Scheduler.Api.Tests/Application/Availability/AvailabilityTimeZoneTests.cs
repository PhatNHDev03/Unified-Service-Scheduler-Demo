using Keyloop.Scheduler.Api.Tests.Fixtures;
using Keyloop.Scheduler.Application.Availability;
using Shouldly;
using static Keyloop.Scheduler.Api.Tests.Fixtures.ZoneWorld;

namespace Keyloop.Scheduler.Api.Tests.Application.Availability;

/// <summary>
/// Audit 003-3 / 003-4 / 003-7: availability on the days the clocks change, in a zone that is not a whole number of hours
/// from UTC, and for opening hours that the clock change makes impossible. Handler level, fake clock, no HTTP.
/// </summary>
public sealed class AvailabilityTimeZoneTests
{
    private static readonly TimeOnly SeedOpen = new(8, 30);   // London seed hours
    private static readonly TimeOnly SeedClose = new(17, 30);

    private static async Task<AvailabilityDto> Availability(string zone, TimeOnly open, TimeOnly close, DateOnly date)
    {
        var store = Store(DealershipIn(zone, open, close));
        var result = await AvailabilityHandler(store).HandleAsync(ZoneWorld.Availability(date));
        result.IsSuccess.ShouldBeTrue();
        return result.Value;
    }

    [Fact]
    public async Task HandleAsync_LondonOnTheSpringForwardDay_UsesBritishSummerTimeForTheWholeDay()
    {
        // 28 March 2027: clocks go forward at 01:00, so 08:30 BST is 07:30Z and 17:30 BST is 16:30Z.
        var availability = await Availability("Europe/London", SeedOpen, SeedClose, new DateOnly(2027, 3, 28));

        availability.Slots.Count.ShouldBe(35);
        availability.Slots[0].ShouldBe(new SlotDto(Utc(2027, 3, 28, 7, 30), Utc(2027, 3, 28, 8, 0)));
        availability.Slots[^1].ShouldBe(new SlotDto(Utc(2027, 3, 28, 16, 0), Utc(2027, 3, 28, 16, 30)));
    }

    [Fact]
    public async Task HandleAsync_LondonOnTheFallBackDay_UsesGreenwichTimeForTheWholeDay()
    {
        // 31 October 2027 has 25 hours; clocks go back at 02:00 BST, long before opening. 08:30 GMT is 08:30Z.
        var availability = await Availability("Europe/London", SeedOpen, SeedClose, new DateOnly(2027, 10, 31));

        availability.Slots.Count.ShouldBe(35);
        availability.Slots[0].ShouldBe(new SlotDto(Utc(2027, 10, 31, 8, 30), Utc(2027, 10, 31, 9, 0)));
        availability.Slots[^1].ShouldBe(new SlotDto(Utc(2027, 10, 31, 17, 0), Utc(2027, 10, 31, 17, 30)));
    }

    [Fact]
    public async Task HandleAsync_OpeningHoursThatCrossTheFallBackChange_AreAnHourLongerInRealTime()
    {
        // 00:30 BST = 23:30Z (30 Oct) to 04:00 GMT = 04:00Z: 4h30 of real time, so 17 starts of 30 minutes, not 13.
        var availability = await Availability("Europe/London", new TimeOnly(0, 30), new TimeOnly(4, 0), new DateOnly(2027, 10, 31));

        availability.Slots.Count.ShouldBe(17);
        availability.Slots[0].StartUtc.ShouldBe(Utc(2027, 10, 30, 23, 30));
        availability.Slots[^1].EndUtc.ShouldBe(Utc(2027, 10, 31, 4, 0));
    }

    [Fact]
    public async Task HandleAsync_KathmanduQuarterHourOffset_ListsStartsOnTheLocalQuarterHourGrid()
    {
        // UTC+05:45: 08:00 local is 02:15Z and 17:00 local is 11:15Z. The 15-minute UTC grid is the local grid (A5).
        var availability = await Availability("Asia/Kathmandu", new TimeOnly(8, 0), new TimeOnly(17, 0), new DateOnly(2027, 1, 12));

        availability.Slots.Count.ShouldBe(35);
        availability.Slots[0].StartUtc.ShouldBe(Utc(2027, 1, 12, 2, 15));
        availability.Slots[^1].EndUtc.ShouldBe(Utc(2027, 1, 12, 11, 15));
        availability.Slots.ShouldAllBe(s => s.StartUtc.Minute % 15 == 0);
    }

    [Theory]
    [InlineData("Asia/Singapore", 0)] // UTC+8: 08:00 local on 2100-01-01 is exactly 2100-01-01T00:00Z, the first refused instant
    [InlineData("Asia/Tokyo", 4)]     // UTC+9: 08:00-08:45 local is 23:00Z-23:45Z on 2099-12-31, still bookable
    public async Task HandleAsync_LastLocalDayBeforeTheBookingBound_ListsOnlyStartsBookingStillAccepts(string zone, int expectedSlots)
    {
        var availability = await Availability(zone, new TimeOnly(8, 0), new TimeOnly(17, 0), new DateOnly(2100, 1, 1));

        availability.Slots.Count.ShouldBe(expectedSlots);
        availability.Slots.ShouldAllBe(s => s.StartUtc < new DateTimeOffset(2100, 1, 1, 0, 0, 0, TimeSpan.Zero));
    }

    [Theory]
    [InlineData(1, 30, 2, 0)]  // 01:30 moves to 02:30 BST (01:30Z), 02:00 BST is 01:00Z: runs backwards
    [InlineData(1, 30, 2, 30)] // both end up at 01:30Z: empty
    public async Task HandleAsync_OpeningHoursMadeImpossibleByTheClockChange_AreClosedForThatDayInsteadOfFailing(
        int openHour, int openMinute, int closeHour, int closeMinute)
    {
        var availability = await Availability(
            "Europe/London", new TimeOnly(openHour, openMinute), new TimeOnly(closeHour, closeMinute), new DateOnly(2027, 3, 28));

        availability.Slots.ShouldBeEmpty();
        availability.TimeZone.ShouldBe("Europe/London");
    }

    [Fact]
    public async Task HandleAsync_TheSameShortHoursOnAnOrdinaryDay_StillHaveTheirSlot()
    {
        // Control: 01:30-02:00 is a normal 30-minute window on 27 March, so the closed day above is the clock change's doing.
        var availability = await Availability("Europe/London", new TimeOnly(1, 30), new TimeOnly(2, 0), new DateOnly(2027, 3, 27));

        availability.Slots.ShouldHaveSingleItem().StartUtc.ShouldBe(Utc(2027, 3, 27, 1, 30));
    }
}
