using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.ValueObjects;

namespace Keyloop.Scheduler.Application.Common;

/// <summary>
/// Everything that turns a dealership's IANA time zone into UTC (A7): the local calendar date of an instant,
/// the opening window, the local day, the 15-minute grid. Shared by availability and booking so both agree.
/// </summary>
public static class DealershipCalendar
{
    private static readonly long GridTicks = TimeSpan.FromMinutes(15).Ticks;

    public static DateOnly LocalDate(Dealership dealership, DateTimeOffset instantUtc) =>
        DateOnly.FromDateTime(ToLocal(dealership, instantUtc));

    /// <summary>
    /// <c>[date + openTime, date + closeTime]</c> in the dealership's zone, as a UTC interval, or <c>null</c> when the
    /// dealership is closed that day: on a clock-change day the two times can convert to an empty or backwards interval
    /// (for example open 01:30 and close 02:00 on the night 01:00-02:00 does not exist). Never throws for that reason.
    /// </summary>
    public static TimeSlot? OpeningWindow(Dealership dealership, DateOnly localDate)
    {
        var zone = Zone(dealership);
        var open = ToUtc(localDate, dealership.OpenTime, zone);
        var close = ToUtc(localDate, dealership.CloseTime, zone);

        return close > open ? new TimeSlot(open, close) : null;
    }

    /// <summary>The whole dealership-local calendar day, <c>[local 00:00, next local 00:00)</c>, as a UTC interval.</summary>
    public static TimeSlot LocalDayRange(Dealership dealership, DateOnly localDate)
    {
        var zone = Zone(dealership);
        return new TimeSlot(
            ToUtc(localDate, TimeOnly.MinValue, zone),
            ToUtc(localDate.AddDays(1), TimeOnly.MinValue, zone));
    }

    /// <summary>True when the local clock time is a whole multiple of 15 minutes (A5), with no seconds or fractions.</summary>
    public static bool IsOnGrid(Dealership dealership, DateTimeOffset instantUtc) =>
        ToLocal(dealership, instantUtc).TimeOfDay.Ticks % GridTicks == 0;

    private static TimeZoneInfo Zone(Dealership dealership) => TimeZoneInfo.FindSystemTimeZoneById(dealership.TimeZone);

    private static DateTime ToLocal(Dealership dealership, DateTimeOffset instantUtc) =>
        TimeZoneInfo.ConvertTimeFromUtc(instantUtc.UtcDateTime, Zone(dealership));

    private static DateTimeOffset ToUtc(DateOnly date, TimeOnly time, TimeZoneInfo zone)
    {
        var local = date.ToDateTime(time, DateTimeKind.Unspecified);

        // A wall-clock time inside a spring-forward gap does not exist; move it one hour forward instead of throwing.
        if (zone.IsInvalidTime(local))
        {
            local = local.AddHours(1);
        }

        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
    }
}
