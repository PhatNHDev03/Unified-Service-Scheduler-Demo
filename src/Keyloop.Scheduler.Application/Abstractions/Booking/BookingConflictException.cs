namespace Keyloop.Scheduler.Application.Abstractions.Booking;

/// <summary>Constraint names, identical to the PostgreSQL exclusion constraints (HLD §6).</summary>
public static class BookingConstraints
{
    public const string Technician = "ex_technician_no_overlap";
    public const string Bay = "ex_bay_no_overlap";
    public const string Vehicle = "ex_vehicle_no_overlap";

    /// <summary>Primary key of <c>idempotency_keys</c>: another request committed this key first.</summary>
    public const string IdempotencyKey = "pk_idempotency_keys";
}

/// <summary>
/// The store refused a commit because another request took the technician, bay or vehicle first
/// (PostgreSQL <c>23P01</c>), or the transaction was a deadlock victim (<c>40P01</c>) or gave up waiting for a lock
/// (<c>55P03</c>); the last two name no constraint. Infrastructure throws it; the booking handler decides whether to retry.
/// </summary>
public sealed class BookingConflictException : Exception
{
    public BookingConflictException(string? constraint, Exception? inner = null, bool lockTimedOut = false)
        : base($"Booking conflict{(constraint is null ? string.Empty : $" on {constraint}")}.", inner)
    {
        Constraint = constraint;
        LockTimedOut = lockTimedOut;
    }

    public string? Constraint { get; }

    public bool LockTimedOut { get; }

    /// <summary>What the metric and the span call this lost race: the constraint, <c>lock_timeout</c> or <c>deadlock</c>.</summary>
    public string Label => Constraint ?? (LockTimedOut ? "lock_timeout" : "deadlock");
}
