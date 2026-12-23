using Keyloop.Scheduler.Domain.Common;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Domain.ValueObjects;

namespace Keyloop.Scheduler.Domain.Entities;

/// <summary>
/// A booking of one technician and one bay for a stored <see cref="TimeSlot"/>.
/// The slot's end is stored, never recomputed from the current service duration (HLD §4).
/// </summary>
public sealed class Appointment : Entity<Guid>
{
    public Appointment(
        Guid id,
        Guid dealershipId,
        Guid customerId,
        Guid vehicleId,
        Guid serviceTypeId,
        Guid technicianId,
        Guid serviceBayId,
        TimeSlot slot,
        AppointmentStatus status,
        DateTimeOffset createdAtUtc,
        DateTimeOffset? cancelledAtUtc = null)
    {
        Guard.Defined(status, nameof(status));
        var created = createdAtUtc.ToUniversalTime();
        var cancelled = cancelledAtUtc?.ToUniversalTime();

        if ((status == AppointmentStatus.Cancelled) != cancelled.HasValue)
        {
            throw new ArgumentException(
                "CancelledAtUtc must be set if and only if the status is Cancelled.",
                nameof(cancelledAtUtc));
        }

        if (cancelled < created)
        {
            throw new ArgumentException("CancelledAtUtc must not be earlier than CreatedAtUtc.", nameof(cancelledAtUtc));
        }

        Id = Guard.NotEmpty(id, nameof(id));
        DealershipId = Guard.NotEmpty(dealershipId, nameof(dealershipId));
        CustomerId = Guard.NotEmpty(customerId, nameof(customerId));
        VehicleId = Guard.NotEmpty(vehicleId, nameof(vehicleId));
        ServiceTypeId = Guard.NotEmpty(serviceTypeId, nameof(serviceTypeId));
        TechnicianId = Guard.NotEmpty(technicianId, nameof(technicianId));
        ServiceBayId = Guard.NotEmpty(serviceBayId, nameof(serviceBayId));
        Slot = slot ?? throw new ArgumentNullException(nameof(slot));
        Status = status;
        CreatedAtUtc = created;
        CancelledAtUtc = cancelled;
    }

    public Guid DealershipId { get; }

    public Guid CustomerId { get; }

    public Guid VehicleId { get; }

    public Guid ServiceTypeId { get; }

    public Guid TechnicianId { get; }

    public Guid ServiceBayId { get; }

    public TimeSlot Slot { get; }

    public AppointmentStatus Status { get; }

    public DateTimeOffset CreatedAtUtc { get; }

    public DateTimeOffset? CancelledAtUtc { get; }

    /// <summary>True when the appointment starts at or before <paramref name="nowUtc"/> (started or in the past).</summary>
    public bool HasStarted(DateTimeOffset nowUtc) => Slot.Start <= nowUtc.ToUniversalTime();

    /// <summary>
    /// A Cancelled copy of this appointment; the original is not changed. Cancelling twice keeps the first timestamp
    /// (idempotent). The row stays for history, the exclusion constraints only look at Confirmed ones.
    /// A clock that is behind <see cref="CreatedAtUtc"/> (skew between servers) is clamped to it instead of throwing.
    /// </summary>
    public Appointment Cancel(DateTimeOffset nowUtc)
    {
        if (Status == AppointmentStatus.Cancelled)
        {
            return this;
        }

        var cancelledAt = nowUtc.ToUniversalTime();
        if (cancelledAt < CreatedAtUtc)
        {
            cancelledAt = CreatedAtUtc;
        }

        return new Appointment(
            Id, DealershipId, CustomerId, VehicleId, ServiceTypeId, TechnicianId, ServiceBayId,
            Slot, AppointmentStatus.Cancelled, CreatedAtUtc, cancelledAt);
    }
}
