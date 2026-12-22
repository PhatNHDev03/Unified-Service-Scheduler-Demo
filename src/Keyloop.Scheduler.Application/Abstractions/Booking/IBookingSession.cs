using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Domain.Services;
using Keyloop.Scheduler.Domain.ValueObjects;

namespace Keyloop.Scheduler.Application.Abstractions.Booking;

/// <summary>
/// One booking attempt = one transaction: look at free resources, add the appointment, commit.
/// Disposing without committing rolls back. The store (not this code) guarantees nobody else won the slot.
/// </summary>
public interface IBookingSession : IAsyncDisposable
{
    /// <summary>
    /// Claims <c>(customerId, key)</c> for this transaction, before anything is booked (HLD §6.2). An unused or expired key
    /// is <see cref="IdempotencyClaim.Claimed"/>; an answered one is a replay (same <paramref name="requestHash"/>) or a mismatch.
    /// With PostgreSQL a request racing another holder of the key waits for it to finish.
    /// </summary>
    Task<IdempotencyClaim> ClaimIdempotencyKeyAsync(
        Guid customerId,
        string key,
        string requestHash,
        DateTimeOffset nowUtc,
        TimeSpan timeToLive,
        CancellationToken ct = default);

    /// <summary>
    /// Asks again about a key this session already claimed, right before answering "vehicle busy" (spec 005): a duplicate
    /// request may have committed in between, and the busy vehicle is then its own appointment, so the answer is a replay.
    /// PostgreSQL always answers <see cref="IdempotencyClaim.Claimed"/>: this transaction holds the key row, so a rival
    /// either already committed (the claim returned a replay) or is blocked until this transaction ends.
    /// </summary>
    Task<IdempotencyClaim> RecheckIdempotencyKeyAsync(
        Guid customerId,
        string key,
        string requestHash,
        DateTimeOffset nowUtc,
        CancellationToken ct = default);

    /// <summary>Stores the response for the claimed key; it commits (or rolls back) together with the appointment.</summary>
    Task SaveIdempotentResponseAsync(Guid customerId, string key, string responseBody, CancellationToken ct = default);

    /// <summary>True when the vehicle has an overlapping <c>Confirmed</c> appointment.</summary>
    Task<bool> IsVehicleBusyAsync(Guid vehicleId, TimeSlot slot, CancellationToken ct = default);

    /// <summary>
    /// Active technicians of the dealership holding the skill with no overlapping <c>Confirmed</c> appointment in
    /// <paramref name="slot"/>, each with their <c>Confirmed</c> count inside <paramref name="localDay"/> and the number of skills they hold, ordered by id.
    /// </summary>
    Task<IReadOnlyList<TechnicianCandidate>> ListFreeTechniciansAsync(
        Guid dealershipId,
        Guid skillId,
        TimeSlot slot,
        TimeSlot localDay,
        CancellationToken ct = default);

    /// <summary>Ids of active bays of that type with no overlapping <c>Confirmed</c> appointment, ordered by id.</summary>
    Task<IReadOnlyList<Guid>> ListFreeBayIdsAsync(
        Guid dealershipId,
        BayType bayType,
        TimeSlot slot,
        CancellationToken ct = default);

    void Add(Appointment appointment);

    /// <exception cref="BookingConflictException">Another transaction took the technician, bay or vehicle.</exception>
    Task CommitAsync(CancellationToken ct = default);
}

public interface IBookingSessionFactory
{
    Task<IBookingSession> BeginAsync(CancellationToken ct = default);
}
