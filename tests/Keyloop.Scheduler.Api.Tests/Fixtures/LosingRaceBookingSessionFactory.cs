using Keyloop.Scheduler.Application.Abstractions.Booking;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Domain.Services;
using Keyloop.Scheduler.Domain.ValueObjects;
using Keyloop.Scheduler.Infrastructure.Mock;

namespace Keyloop.Scheduler.Api.Tests.Fixtures;

/// <summary>
/// Decorates a real booking session factory so the first <c>losses</c> commits "lose a race": the store reports a
/// conflict instead of saving. Optionally a rival really takes the same technician and bay first, which is what a
/// concurrent request would have done. Lets handler tests exercise the retry loop deterministically.
/// </summary>
public sealed class LosingRaceBookingSessionFactory : IBookingSessionFactory
{
    private readonly IBookingSessionFactory _inner;
    private readonly InMemorySchedulerStore _store;
    private readonly int _losses;
    private readonly string? _constraint;
    private readonly bool _rivalTakesResources;
    private int _commits;

    public LosingRaceBookingSessionFactory(
        IBookingSessionFactory inner,
        InMemorySchedulerStore store,
        int losses,
        string? constraint,
        bool rivalTakesResources = false)
    {
        _inner = inner;
        _store = store;
        _losses = losses;
        _constraint = constraint;
        _rivalTakesResources = rivalTakesResources;
    }

    public int SessionsBegun { get; private set; }

    public async Task<IBookingSession> BeginAsync(CancellationToken ct = default)
    {
        SessionsBegun++;
        return new Session(await _inner.BeginAsync(ct), this);
    }

    private sealed class Session : IBookingSession
    {
        private readonly IBookingSession _inner;
        private readonly LosingRaceBookingSessionFactory _owner;
        private Appointment? _pending;

        public Session(IBookingSession inner, LosingRaceBookingSessionFactory owner)
        {
            _inner = inner;
            _owner = owner;
        }

        public Task<IdempotencyClaim> ClaimIdempotencyKeyAsync(
            Guid customerId, string key, string requestHash, DateTimeOffset nowUtc, TimeSpan timeToLive, CancellationToken ct = default) =>
            _inner.ClaimIdempotencyKeyAsync(customerId, key, requestHash, nowUtc, timeToLive, ct);

        public Task<IdempotencyClaim> RecheckIdempotencyKeyAsync(
            Guid customerId, string key, string requestHash, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            _inner.RecheckIdempotencyKeyAsync(customerId, key, requestHash, nowUtc, ct);

        public Task SaveIdempotentResponseAsync(Guid customerId, string key, string responseBody, CancellationToken ct = default) =>
            _inner.SaveIdempotentResponseAsync(customerId, key, responseBody, ct);

        public Task<bool> IsVehicleBusyAsync(Guid vehicleId, TimeSlot slot, CancellationToken ct = default) =>
            _inner.IsVehicleBusyAsync(vehicleId, slot, ct);

        public Task<IReadOnlyList<TechnicianCandidate>> ListFreeTechniciansAsync(
            Guid dealershipId, Guid skillId, TimeSlot slot, TimeSlot localDay, CancellationToken ct = default) =>
            _inner.ListFreeTechniciansAsync(dealershipId, skillId, slot, localDay, ct);

        public Task<IReadOnlyList<Guid>> ListFreeBayIdsAsync(
            Guid dealershipId, BayType bayType, TimeSlot slot, CancellationToken ct = default) =>
            _inner.ListFreeBayIdsAsync(dealershipId, bayType, slot, ct);

        public void Add(Appointment appointment)
        {
            _pending = appointment;
            _inner.Add(appointment);
        }

        public async Task CommitAsync(CancellationToken ct = default)
        {
            if (_owner._commits++ < _owner._losses)
            {
                if (_owner._rivalTakesResources && _pending is { } p)
                {
                    var rival = new Appointment(
                        Guid.NewGuid(), p.DealershipId, Guid.NewGuid(), Guid.NewGuid(), p.ServiceTypeId,
                        p.TechnicianId, p.ServiceBayId, p.Slot, AppointmentStatus.Confirmed, p.CreatedAtUtc);
                    _owner._store.TryAddAppointment(rival, out _);
                }

                throw new BookingConflictException(_owner._constraint);
            }

            await _inner.CommitAsync(ct);
        }

        public ValueTask DisposeAsync() => _inner.DisposeAsync();
    }
}
