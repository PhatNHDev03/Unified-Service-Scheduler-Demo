using Keyloop.Scheduler.Application.Abstractions.Booking;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Domain.Services;
using Keyloop.Scheduler.Domain.ValueObjects;

namespace Keyloop.Scheduler.Api.Tests.Fixtures;

/// <summary>
/// Decorates a real booking session factory and runs a hook before every store call. A test can use the hook to make
/// "another request" do something at an exact moment (deterministic race), or throw to simulate a store failure.
/// The hook gets the operation name (<see cref="Operations"/>) and the 1-based number of the session (= attempt).
/// </summary>
public sealed class ScriptedBookingSessionFactory : IBookingSessionFactory
{
    public static class Operations
    {
        public const string Begin = "begin";
        public const string Claim = "claim";
        public const string Recheck = "recheck";
        public const string Vehicle = "vehicle";
        public const string Technicians = "technicians";
        public const string Bays = "bays";
        public const string Save = "save";
        public const string Commit = "commit";
    }

    private readonly IBookingSessionFactory _inner;
    private int _sessions;

    public ScriptedBookingSessionFactory(IBookingSessionFactory inner, Func<string, int, Task>? before = null)
    {
        _inner = inner;
        Before = before;
    }

    public Func<string, int, Task>? Before { get; set; }

    public int SessionsBegun => _sessions;

    public async Task<IBookingSession> BeginAsync(CancellationToken ct = default)
    {
        var number = Interlocked.Increment(ref _sessions);
        await RunAsync(Operations.Begin, number);
        return new Session(await _inner.BeginAsync(ct), this, number);
    }

    private Task RunAsync(string operation, int session) => Before?.Invoke(operation, session) ?? Task.CompletedTask;

    private sealed class Session : IBookingSession
    {
        private readonly IBookingSession _inner;
        private readonly ScriptedBookingSessionFactory _owner;
        private readonly int _number;

        public Session(IBookingSession inner, ScriptedBookingSessionFactory owner, int number)
        {
            _inner = inner;
            _owner = owner;
            _number = number;
        }

        public async Task<IdempotencyClaim> ClaimIdempotencyKeyAsync(
            Guid customerId, string key, string requestHash, DateTimeOffset nowUtc, TimeSpan timeToLive, CancellationToken ct = default)
        {
            await _owner.RunAsync(Operations.Claim, _number);
            return await _inner.ClaimIdempotencyKeyAsync(customerId, key, requestHash, nowUtc, timeToLive, ct);
        }

        public async Task<IdempotencyClaim> RecheckIdempotencyKeyAsync(
            Guid customerId, string key, string requestHash, DateTimeOffset nowUtc, CancellationToken ct = default)
        {
            await _owner.RunAsync(Operations.Recheck, _number);
            return await _inner.RecheckIdempotencyKeyAsync(customerId, key, requestHash, nowUtc, ct);
        }

        public async Task SaveIdempotentResponseAsync(Guid customerId, string key, string responseBody, CancellationToken ct = default)
        {
            await _owner.RunAsync(Operations.Save, _number);
            await _inner.SaveIdempotentResponseAsync(customerId, key, responseBody, ct);
        }

        public async Task<bool> IsVehicleBusyAsync(Guid vehicleId, TimeSlot slot, CancellationToken ct = default)
        {
            await _owner.RunAsync(Operations.Vehicle, _number);
            return await _inner.IsVehicleBusyAsync(vehicleId, slot, ct);
        }

        public async Task<IReadOnlyList<TechnicianCandidate>> ListFreeTechniciansAsync(
            Guid dealershipId, Guid skillId, TimeSlot slot, TimeSlot localDay, CancellationToken ct = default)
        {
            await _owner.RunAsync(Operations.Technicians, _number);
            return await _inner.ListFreeTechniciansAsync(dealershipId, skillId, slot, localDay, ct);
        }

        public async Task<IReadOnlyList<Guid>> ListFreeBayIdsAsync(
            Guid dealershipId, BayType bayType, TimeSlot slot, CancellationToken ct = default)
        {
            await _owner.RunAsync(Operations.Bays, _number);
            return await _inner.ListFreeBayIdsAsync(dealershipId, bayType, slot, ct);
        }

        public void Add(Appointment appointment) => _inner.Add(appointment);

        public async Task CommitAsync(CancellationToken ct = default)
        {
            await _owner.RunAsync(Operations.Commit, _number);
            await _inner.CommitAsync(ct);
        }

        public ValueTask DisposeAsync() => _inner.DisposeAsync();
    }
}
