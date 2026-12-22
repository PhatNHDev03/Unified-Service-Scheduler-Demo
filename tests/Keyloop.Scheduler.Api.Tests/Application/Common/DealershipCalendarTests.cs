using Keyloop.Scheduler.Application.Common;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.ValueObjects;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Application.Common;

public sealed class DealershipCalendarTests
{
    private static readonly DateTimeOffset Created = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static Dealership Saigon() => new(
        Guid.NewGuid(), "Saigon", "A", "Asia/Ho_Chi_Minh", new TimeOnly(8, 0), new TimeOnly(17, 0), Created);

    private static Dealership London() => new(
        Guid.NewGuid(), "London", "A", "Europe/London", new TimeOnly(8, 30), new TimeOnly(17, 30), Created);

    private static DateTimeOffset Utc(int year, int month, int day, int hour, int minute = 0) =>
        new(year, month, day, hour, minute, 0, TimeSpan.Zero);

    [Fact]
    public void LocalDate_LateEveningUtc_IsAlreadyTomorrowInSaigon()
    {
        // 20:00Z on 11 Jan = 03:00 on 12 Jan in UTC+7.
        DealershipCalendar.LocalDate(Saigon(), Utc(2027, 1, 11, 20)).ShouldBe(new DateOnly(2027, 1, 12));
    }

    [Fact]
    public void LocalDate_EarlyMorningUtc_IsStillTheSameDayInSaigon()
    {
        DealershipCalendar.LocalDate(Saigon(), Utc(2027, 1, 12, 1)).ShouldBe(new DateOnly(2027, 1, 12));
    }

    [Fact]
    public void OpeningWindow_Saigon_IsConvertedToUtc()
    {
        var window = DealershipCalendar.OpeningWindow(Saigon(), new DateOnly(2027, 1, 12));

        window.ShouldBe(new TimeSlot(Utc(2027, 1, 12, 1), Utc(2027, 1, 12, 10)));
    }

    [Fact]
    public void OpeningWindow_LondonSummer_UsesBritishSummerTime()
    {
        var window = DealershipCalendar.OpeningWindow(London(), new DateOnly(2027, 7, 12));

        window.ShouldBe(new TimeSlot(Utc(2027, 7, 12, 7, 30), Utc(2027, 7, 12, 16, 30)));
    }

    [Fact]
    public void LocalDayRange_Saigon_RunsFromLocalMidnightToNextLocalMidnight()
    {
        var range = DealershipCalendar.LocalDayRange(Saigon(), new DateOnly(2027, 1, 12));

        range.ShouldBe(new TimeSlot(Utc(2027, 1, 11, 17), Utc(2027, 1, 12, 17)));
    }

    [Fact]
    public void LocalDayRange_OnTheDayClocksGoForward_IsOnlyTwentyThreeHoursLong()
    {
        // UK clocks go forward at 01:00 on 28 March 2027.
        var range = DealershipCalendar.LocalDayRange(London(), new DateOnly(2027, 3, 28));

        (range.End - range.Start).ShouldBe(TimeSpan.FromHours(23));
    }

    [Theory]
    [InlineData(2, 0, true)]
    [InlineData(2, 15, true)]
    [InlineData(2, 45, true)]
    [InlineData(2, 10, false)]
    [InlineData(2, 1, false)]
    public void IsOnGrid_ChecksTheFifteenMinuteGrid(int hour, int minute, bool expected)
    {
        DealershipCalendar.IsOnGrid(Saigon(), Utc(2027, 1, 12, hour, minute)).ShouldBe(expected);
    }

    [Fact]
    public void IsOnGrid_WithSecondsOrFractions_IsFalse()
    {
        DealershipCalendar.IsOnGrid(Saigon(), Utc(2027, 1, 12, 2).AddSeconds(1)).ShouldBeFalse();
        DealershipCalendar.IsOnGrid(Saigon(), Utc(2027, 1, 12, 2).AddMilliseconds(1)).ShouldBeFalse();
    }

    [Fact]
    public void IsOnGrid_UsesTheDealershipLocalClock_NotUtc()
    {
        // Kathmandu (UTC+05:45): 02:00Z is 07:45 local, on the local grid; 02:10Z is 07:55 local, off it.
        var kathmandu = new Dealership(
            Guid.NewGuid(), "K", "A", "Asia/Kathmandu", new TimeOnly(8, 0), new TimeOnly(17, 0), Created);

        DealershipCalendar.IsOnGrid(kathmandu, Utc(2027, 1, 12, 2)).ShouldBeTrue();
        DealershipCalendar.IsOnGrid(kathmandu, Utc(2027, 1, 12, 2, 10)).ShouldBeFalse();
    }

    [Fact]
    public void OpeningWindow_WhenOpeningTimeFallsInTheClockChangeGap_DoesNotThrow()
    {
        // 01:30 does not exist in London on 28 March 2027 (01:00 -> 02:00).
        var early = new Dealership(
            Guid.NewGuid(), "Early", "A", "Europe/London", new TimeOnly(1, 30), new TimeOnly(10, 0), Created);

        var window = Should.NotThrow(() => DealershipCalendar.OpeningWindow(early, new DateOnly(2027, 3, 28)));

        window.ShouldNotBeNull().Start.ShouldBe(Utc(2027, 3, 28, 1, 30)); // shifted forward one hour to 02:30 BST
    }

    private static Dealership LondonWith(int openHour, int openMinute, int closeHour, int closeMinute) => new(
        Guid.NewGuid(), "London", "A", "Europe/London",
        new TimeOnly(openHour, openMinute), new TimeOnly(closeHour, closeMinute), Created);

    [Fact]
    public void OpeningWindow_OpeningMovedForwardPastClosing_IsNullBecauseTheDealershipIsClosedThatDay()
    {
        // 28 March 2027, London: 01:30 does not exist (moved to 02:30 BST = 01:30Z) but 02:00 BST (= 01:00Z) does,
        // so the converted window would run backwards. That day is closed instead of an exception (spec 001/003).
        var window = DealershipCalendar.OpeningWindow(LondonWith(1, 30, 2, 0), new DateOnly(2027, 3, 28));

        window.ShouldBeNull();
    }

    [Fact]
    public void OpeningWindow_OpeningAndClosingBothMoveToTheSameInstant_IsNullBecauseTheWindowIsEmpty()
    {
        // 01:30 and 02:30 both become 01:30Z: an empty window.
        var window = DealershipCalendar.OpeningWindow(LondonWith(1, 30, 2, 30), new DateOnly(2027, 3, 28));

        window.ShouldBeNull();
    }

    [Fact]
    public void OpeningWindow_SameHoursOnAnOrdinaryDay_IsAThirtyMinuteWindow()
    {
        // Control for the two tests above: the hours themselves are fine, only the clock change day is special.
        var window = DealershipCalendar.OpeningWindow(LondonWith(1, 30, 2, 0), new DateOnly(2027, 3, 27));

        window.ShouldBe(new TimeSlot(Utc(2027, 3, 27, 1, 30), Utc(2027, 3, 27, 2)));
    }

    [Fact]
    public void LocalDayRange_OnTheDayClocksGoBack_IsTwentyFiveHoursLong()
    {
        // UK clocks go back at 02:00 BST on 31 October 2027.
        var range = DealershipCalendar.LocalDayRange(London(), new DateOnly(2027, 10, 31));

        range.ShouldBe(new TimeSlot(Utc(2027, 10, 30, 23), Utc(2027, 11, 1, 0)));
        (range.End - range.Start).ShouldBe(TimeSpan.FromHours(25));
    }

    [Fact]
    public void OpeningWindow_LondonOnTheDaysTheClocksChange_UsesTheOffsetOfEachClockTime()
    {
        // Seed hours 08:30-17:30. Spring forward (28 Mar): both are BST (UTC+1). Fall back (31 Oct): both are GMT (UTC+0).
        // A window computed as "local midnight + 08:30" would be an hour off on both days.
        DealershipCalendar.OpeningWindow(London(), new DateOnly(2027, 3, 28))
            .ShouldBe(new TimeSlot(Utc(2027, 3, 28, 7, 30), Utc(2027, 3, 28, 16, 30)));
        DealershipCalendar.OpeningWindow(London(), new DateOnly(2027, 10, 31))
            .ShouldBe(new TimeSlot(Utc(2027, 10, 31, 8, 30), Utc(2027, 10, 31, 17, 30)));
    }

    [Fact]
    public void OpeningWindow_WindowThatCrossesTheFallBackChange_IsAnHourLongerThanTheLocalClockSays()
    {
        // 00:30 BST (UTC+1) = 23:30Z on 30 Oct; 04:00 GMT (UTC+0) = 04:00Z on 31 Oct: 4h30 of real time for 3h30 of clock.
        var window = DealershipCalendar.OpeningWindow(LondonWith(0, 30, 4, 0), new DateOnly(2027, 10, 31));

        window.ShouldBe(new TimeSlot(Utc(2027, 10, 30, 23, 30), Utc(2027, 10, 31, 4)));
    }

    [Fact]
    public void OpeningWindow_OpeningTimeInTheRepeatedHour_UsesTheSecondOccurrence()
    {
        // 01:30 happens twice on 31 Oct 2027 (BST then GMT). The conversion picks the standard-time one (01:30Z).
        // Documented in spec 003 so nobody is surprised; the seeded dealerships never open in that hour.
        var window = DealershipCalendar.OpeningWindow(LondonWith(1, 30, 4, 0), new DateOnly(2027, 10, 31));

        window.ShouldBe(new TimeSlot(Utc(2027, 10, 31, 1, 30), Utc(2027, 10, 31, 4)));
    }

    [Fact]
    public void OpeningWindow_Kathmandu_UsesTheQuarterHourOffset()
    {
        var kathmandu = new Dealership(
            Guid.NewGuid(), "K", "A", "Asia/Kathmandu", new TimeOnly(8, 0), new TimeOnly(17, 0), Created);

        // UTC+05:45: 08:00 local = 02:15Z, 17:00 local = 11:15Z.
        DealershipCalendar.OpeningWindow(kathmandu, new DateOnly(2027, 1, 12))
            .ShouldBe(new TimeSlot(Utc(2027, 1, 12, 2, 15), Utc(2027, 1, 12, 11, 15)));
    }
}
