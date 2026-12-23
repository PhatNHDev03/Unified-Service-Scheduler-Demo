using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Domain.ValueObjects;

namespace Keyloop.Scheduler.Domain.Services;

/// <summary>
/// Pure slot search for one dealership-day (HLD §5.2). No I/O and no clock: everything it needs is passed in,
/// so the business rule is easy to test and to explain.
/// </summary>
public static class AvailabilityCalculator
{
    /// <summary>Start times are aligned to this many minutes (A5).</summary>
    public const int GridMinutes = 15;

    /// <summary>
    /// Lists every start on the 15-minute grid inside <paramref name="openingWindow"/> where the whole
    /// <paramref name="duration"/> fits before closing, the start is after <paramref name="nowUtc"/>, and at least one
    /// technician <b>and</b> one bay are free (no overlapping <c>Confirmed</c> appointment).
    /// </summary>
    /// <remarks>
    /// <paramref name="technicianIds"/> and <paramref name="bayIds"/> must already be the qualified, active resources.
    /// Linear scan on purpose: a resource has only a handful of appointments per day.
    /// The grid is applied in UTC, which equals the local grid because every IANA UTC offset is a multiple of 15 minutes.
    /// </remarks>
    public static IReadOnlyList<TimeSlot> FindFreeSlots(
        TimeSlot openingWindow,
        TimeSpan duration,
        DateTimeOffset nowUtc,
        IReadOnlyCollection<Guid> technicianIds,
        IReadOnlyCollection<Guid> bayIds,
        IReadOnlyCollection<Appointment> appointments)
    {
        ArgumentNullException.ThrowIfNull(openingWindow);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);

        var confirmed = appointments.Where(a => a.Status == AppointmentStatus.Confirmed).ToList();
        var now = nowUtc.ToUniversalTime();
        var slots = new List<TimeSlot>();

        for (var start = FirstGridPointAtOrAfter(openingWindow.Start);
             start + duration <= openingWindow.End;
             start = start.AddMinutes(GridMinutes))
        {
            if (start <= now)
            {
                continue;
            }

            var candidate = new TimeSlot(start, start + duration);
            var technicianFree = technicianIds.Any(id => IsFree(candidate, confirmed.Where(a => a.TechnicianId == id)));
            var bayFree = bayIds.Any(id => IsFree(candidate, confirmed.Where(a => a.ServiceBayId == id)));

            if (technicianFree && bayFree)
            {
                slots.Add(candidate);
            }
        }

        return slots;
    }

    private static bool IsFree(TimeSlot candidate, IEnumerable<Appointment> resourceAppointments) =>
        !resourceAppointments.Any(a => a.Slot.Overlaps(candidate));

    private static DateTimeOffset FirstGridPointAtOrAfter(DateTimeOffset value)
    {
        var gridTicks = TimeSpan.FromMinutes(GridMinutes).Ticks;
        var remainder = value.UtcTicks % gridTicks;
        return remainder == 0 ? value : value.AddTicks(gridTicks - remainder);
    }
}
