namespace Keyloop.Scheduler.Application.Common;

/// <summary>
/// The far end of the booking calendar, shared by booking (which refuses later starts with <c>start_out_of_range</c>) and by
/// availability (which must never advertise a slot that booking would refuse).
/// </summary>
public static class BookingLimits
{
    /// <summary>Bookings start before 1 Jan 2100 (UTC). A technical bound, not a business rule: it rejects absurd years cleanly.</summary>
    public static readonly DateTimeOffset MaxStartUtc = new(2100, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// The first dealership-local date that cannot hold a bookable start in any time zone: the earliest instant of local date
    /// 2100-01-02 is 2100-01-01 10:00 UTC (UTC+14), already past <see cref="MaxStartUtc"/>. Earlier dates are searched and
    /// their slots filtered; this one and later ones are answered with no slots (and never reach <c>DateOnly</c>/<c>DateTimeOffset</c> limits).
    /// </summary>
    public static readonly DateOnly FirstUnbookableLocalDate = new(2100, 1, 2);
}
