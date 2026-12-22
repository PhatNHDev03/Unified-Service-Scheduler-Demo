using Keyloop.Scheduler.Application.Appointments;
using Shouldly;
using static Keyloop.Scheduler.Api.Tests.Fixtures.ZoneWorld;

namespace Keyloop.Scheduler.Api.Tests.Application.Appointments;

/// <summary>Audit 001-8 / 003-3 / 003-4: booking on the days the clocks change and inside hours the change makes impossible.</summary>
public sealed class BookAppointmentTimeZoneTests
{
    private static readonly TimeOnly SeedOpen = new(8, 30);   // London seed hours
    private static readonly TimeOnly SeedClose = new(17, 30);

    private static Task<Keyloop.Scheduler.Domain.Errors.Result<AppointmentDto>> TryBook(
        string zone, TimeOnly open, TimeOnly close, DateTimeOffset start) =>
        BookingHandler(Store(DealershipIn(zone, open, close))).HandleAsync(Book(start));

    [Theory]
    [InlineData(7, 30, true)]   // exactly at opening: 08:30 BST
    [InlineData(7, 15, false)]  // 08:15 BST, before opening
    [InlineData(16, 0, true)]   // 17:00 BST + 30 min ends exactly at closing 17:30 BST = 16:30Z
    [InlineData(16, 15, false)] // would end at 16:45Z, after closing
    [InlineData(8, 30, true)]   // 09:30 BST, plain daytime
    public async Task HandleAsync_LondonOnTheSpringForwardDay_AppliesBritishSummerTimeToOpeningHours(int hour, int minute, bool accepted)
    {
        var result = await TryBook("Europe/London", SeedOpen, SeedClose, Utc(2027, 3, 28, hour, minute));

        if (accepted)
        {
            result.IsSuccess.ShouldBeTrue();
            result.Value.StartUtc.ShouldBe(Utc(2027, 3, 28, hour, minute));
        }
        else
        {
            result.Error.ShouldBe(BookingErrors.OutsideOpeningHours);
        }
    }

    [Theory]
    [InlineData(8, 30, true)]   // exactly at opening: 08:30 GMT
    [InlineData(8, 15, false)]
    [InlineData(17, 0, true)]   // ends exactly at closing 17:30Z
    [InlineData(17, 15, false)]
    [InlineData(7, 30, false)]  // 07:30Z is 07:30 GMT: before opening (a wrong "still BST" offset would accept it)
    public async Task HandleAsync_LondonOnTheFallBackDay_AppliesGreenwichTimeToOpeningHours(int hour, int minute, bool accepted)
    {
        var result = await TryBook("Europe/London", SeedOpen, SeedClose, Utc(2027, 10, 31, hour, minute));

        if (accepted)
        {
            result.IsSuccess.ShouldBeTrue();
        }
        else
        {
            result.Error.ShouldBe(BookingErrors.OutsideOpeningHours);
        }
    }

    [Theory]
    [InlineData(23, 30, 30, true)]  // 00:30 BST on 31 Oct: exactly at opening (the window starts the evening before in UTC)
    [InlineData(23, 15, 30, false)] // 00:15 BST, before opening
    [InlineData(3, 30, 31, true)]   // 03:30 GMT + 30 min ends exactly at closing 04:00 GMT
    [InlineData(3, 45, 31, false)]  // would end at 04:15 GMT
    public async Task HandleAsync_OpeningHoursThatCrossTheFallBackChange_AreMeasuredInRealTime(int hour, int minute, int day, bool accepted)
    {
        var start = day == 30 ? Utc(2027, 10, 30, hour, minute) : Utc(2027, 10, 31, hour, minute);

        var result = await TryBook("Europe/London", new TimeOnly(0, 30), new TimeOnly(4, 0), start);

        result.IsSuccess.ShouldBe(accepted);
        if (!accepted)
        {
            result.Error.ShouldBe(BookingErrors.OutsideOpeningHours);
        }
    }

    [Theory]
    [InlineData(1, 30, 2, 0)]
    [InlineData(1, 30, 2, 30)]
    public async Task HandleAsync_OpeningHoursMadeImpossibleByTheClockChange_ReturnsOutsideOpeningHoursInsteadOfFailing(
        int openHour, int openMinute, int closeHour, int closeMinute)
    {
        // Any valid start that day is refused: the dealership is closed on 28 March 2027 (it used to throw, a 500).
        var result = await TryBook(
            "Europe/London", new TimeOnly(openHour, openMinute), new TimeOnly(closeHour, closeMinute), Utc(2027, 3, 28, 1, 30));

        result.Error.ShouldBe(BookingErrors.OutsideOpeningHours);
    }

    [Fact]
    public async Task HandleAsync_TheSameHoursOnAnOrdinaryDay_AcceptTheBooking()
    {
        var result = await TryBook("Europe/London", new TimeOnly(1, 30), new TimeOnly(2, 0), Utc(2027, 3, 27, 1, 30));

        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task HandleAsync_KathmanduQuarterHourOffset_AcceptsOpeningAndRefusesTheQuarterBefore()
    {
        // UTC+05:45: opening 08:00 local is 02:15Z.
        (await TryBook("Asia/Kathmandu", new TimeOnly(8, 0), new TimeOnly(17, 0), Utc(2027, 1, 12, 2, 15))).IsSuccess.ShouldBeTrue();
        (await TryBook("Asia/Kathmandu", new TimeOnly(8, 0), new TimeOnly(17, 0), Utc(2027, 1, 12, 2, 0))).Error
            .ShouldBe(BookingErrors.OutsideOpeningHours);
    }
}
