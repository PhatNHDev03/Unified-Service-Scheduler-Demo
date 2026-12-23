using Keyloop.Scheduler.Application.Abstractions.Booking;
using Keyloop.Scheduler.Domain.Common;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Domain.Services;
using Keyloop.Scheduler.Domain.ValueObjects;

namespace Keyloop.Scheduler.Infrastructure.Mock;

public sealed class InMemoryBookingSessionFactory : IBookingSessionFactory
{
    private readonly InMemorySchedulerStore _store;

    public InMemoryBookingSessionFactory(InMemorySchedulerStore store)
    {
        _store = store;
    }

    public Task<IBookingSession> BeginAsync(CancellationToken ct = default) =>
        Task.FromResult<IBookingSession>(new InMemoryBookingSession(_store));
}

/// <summary>
/// Reads are plain snapshots (like a read-committed transaction); <see cref="CommitAsync"/> re-checks overlap atomically,
/// exactly where PostgreSQL's exclusion constraints would fire.
/// </summary>
public sealed class InMemoryBookingSession : IBookingSession
{
    private readonly InMemorySchedulerStore _store;
    private Appointment? _pending;
    private (Guid CustomerId, string Key, string Hash, DateTimeOffset Now, DateTimeOffset Expires)? _claimed;
    private IdempotencyRecord? _record;

    public InMemoryBookingSession(InMemorySchedulerStore store)
    {
        _store = store;
    }

    public Task<IdempotencyClaim> ClaimIdempotencyKeyAsync(
        Guid customerId,
        string key,
        string requestHash,
        DateTimeOffset nowUtc,
        TimeSpan timeToLive,
        CancellationToken ct = default)
    {
        // No waiting in memory: the claim only looks. The atomic check happens in CommitAsync, under the store's lock.
        var existing = _store.FindIdempotencyRecord(customerId, key, nowUtc);
        if (existing is null)
        {
            _claimed = (customerId, key, requestHash, nowUtc, nowUtc + timeToLive);
            return Task.FromResult(IdempotencyClaim.Claimed);
        }

        return Task.FromResult(existing.RequestHash == requestHash
            ? IdempotencyClaim.Replay(existing.ResponseBody)
            : IdempotencyClaim.PayloadMismatch);
    }

    public Task<IdempotencyClaim> RecheckIdempotencyKeyAsync(
        Guid customerId,
        string key,
        string requestHash,
        DateTimeOffset nowUtc,
        CancellationToken ct = default)
    {
        // Looks at the committed records again: a duplicate request may have committed since our claim.
        var existing = _store.FindIdempotencyRecord(customerId, key, nowUtc);
        if (existing is null)
        {
            return Task.FromResult(IdempotencyClaim.Claimed);
        }

        return Task.FromResult(existing.RequestHash == requestHash
            ? IdempotencyClaim.Replay(existing.ResponseBody)
            : IdempotencyClaim.PayloadMismatch);
    }

    public Task SaveIdempotentResponseAsync(Guid customerId, string key, string responseBody, CancellationToken ct = default)
    {
        var claimed = _claimed ?? throw new InvalidOperationException("The idempotency key was not claimed in this session.");
        _record = new IdempotencyRecord(claimed.CustomerId, claimed.Key, claimed.Hash, responseBody, claimed.Expires);
        return Task.CompletedTask;
    }

    public Task<bool> IsVehicleBusyAsync(Guid vehicleId, TimeSlot slot, CancellationToken ct = default) =>
        Task.FromResult(Confirmed().Any(a => a.VehicleId == vehicleId && a.Slot.Overlaps(slot)));

    public Task<IReadOnlyList<TechnicianCandidate>> ListFreeTechniciansAsync(
        Guid dealershipId,
        Guid skillId,
        TimeSlot slot,
        TimeSlot localDay,
        CancellationToken ct = default)
    {
        var confirmed = Confirmed().Where(a => a.DealershipId == dealershipId).ToList();

        IReadOnlyList<TechnicianCandidate> candidates = _store.SnapshotTechnicians()
            .Where(t => t.DealershipId == dealershipId && t.IsActive && t.HasSkill(skillId))
            .Where(t => !confirmed.Any(a => a.TechnicianId == t.Id && a.Slot.Overlaps(slot)))
            .OrderBy(t => t.Id, RfcUuidComparer.Instance)
            .Select(t => new TechnicianCandidate(
                t.Id,
                confirmed.Count(a => a.TechnicianId == t.Id && a.Slot.Start >= localDay.Start && a.Slot.Start < localDay.End),
                t.SkillIds.Count))
            .ToList();
        return Task.FromResult(candidates);
    }

    public Task<IReadOnlyList<Guid>> ListFreeBayIdsAsync(
        Guid dealershipId,
        BayType bayType,
        TimeSlot slot,
        CancellationToken ct = default)
    {
        var confirmed = Confirmed().Where(a => a.DealershipId == dealershipId).ToList();

        IReadOnlyList<Guid> bayIds = _store.SnapshotServiceBays()
            .Where(b => b.DealershipId == dealershipId && b.IsActive && b.BayType == bayType)
            .Where(b => !confirmed.Any(a => a.ServiceBayId == b.Id && a.Slot.Overlaps(slot)))
            .OrderBy(b => b.Id, RfcUuidComparer.Instance)
            .Select(b => b.Id)
            .ToList();
        return Task.FromResult(bayIds);
    }

    public void Add(Appointment appointment) => _pending = appointment;

    public Task CommitAsync(CancellationToken ct = default)
    {
        if (_pending is null)
        {
            return Task.CompletedTask;
        }

        if (!_store.TryAddAppointment(_pending, _record, _claimed?.Now ?? default, out var constraint))
        {
            throw new BookingConflictException(constraint);
        }

        _pending = null;
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private IEnumerable<Appointment> Confirmed() =>
        _store.SnapshotAppointments().Where(a => a.Status == AppointmentStatus.Confirmed);
}
