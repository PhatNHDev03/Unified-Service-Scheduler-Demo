using System.Data;
using System.Globalization;
using Keyloop.Scheduler.Application.Abstractions.Booking;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Domain.Services;
using Keyloop.Scheduler.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Keyloop.Scheduler.Infrastructure.Persistence.Postgres;

public sealed class PostgresBookingSessionFactory : IBookingSessionFactory
{
    /// <summary>How long one statement may wait for a lock held by another booking before the attempt is given up and retried.</summary>
    public static readonly TimeSpan DefaultLockTimeout = TimeSpan.FromSeconds(5);

    private readonly IDbContextFactory<SchedulerDbContext> _factory;
    private readonly TimeSpan _lockTimeout;
    private readonly ILogger<PostgresBookingSession> _logger;

    public PostgresBookingSessionFactory(
        IDbContextFactory<SchedulerDbContext> factory, TimeSpan? lockTimeout = null, ILogger<PostgresBookingSession>? logger = null)
    {
        _factory = factory;
        _lockTimeout = lockTimeout ?? DefaultLockTimeout;
        _logger = logger ?? NullLogger<PostgresBookingSession>.Instance;
    }

    public async Task<IBookingSession> BeginAsync(CancellationToken ct = default)
    {
        // A fresh DbContext and transaction per attempt: nothing from a lost race can leak into the retry.
        var db = await _factory.CreateDbContextAsync(ct);
        IDbContextTransaction? transaction = null;
        try
        {
            transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

            // Without a limit a request behind a stuck holder would wait for the 30 s command timeout and end as a 500.
            // lock_timeout (55P03) turns that wait into a retryable conflict. set_config(..., true) = SET LOCAL, with a parameter.
            var timeout = ((long)_lockTimeout.TotalMilliseconds).ToString(CultureInfo.InvariantCulture) + "ms";
            await db.Database.ExecuteSqlAsync($"SELECT set_config('lock_timeout', {timeout}, true)", ct);

            return new PostgresBookingSession(db, transaction, _logger);
        }
        catch
        {
            // The caller never got a session, so nobody else will dispose these.
            if (transaction is not null)
            {
                await transaction.DisposeAsync();
            }

            await db.DisposeAsync();
            throw;
        }
    }
}

/// <summary>
/// Which PostgreSQL errors mean "another booking got there first, try again with fresh data" (HLD §5.1, §6.1):
/// <c>23P01</c> exclusion violation (technician, bay or vehicle taken), <c>40P01</c> deadlock victim, <c>55P03</c> lock timeout.
/// Anything else (for example <c>23505</c> unique violation, a dropped connection) is a real failure and stays an exception.
/// </summary>
public static class PostgresConflicts
{
    public static BookingConflictException? AsConflict(Exception exception)
    {
        for (var cause = exception; cause is not null; cause = cause.InnerException)
        {
            if (cause is PostgresException pg)
            {
                return pg.SqlState switch
                {
                    PostgresErrorCodes.ExclusionViolation => new BookingConflictException(pg.ConstraintName, exception),
                    PostgresErrorCodes.DeadlockDetected => new BookingConflictException(null, exception),
                    PostgresErrorCodes.LockNotAvailable => new BookingConflictException(null, exception, lockTimedOut: true),
                    _ => null,
                };
            }
        }

        return null;
    }
}

/// <summary>
/// One transaction. The queries tell the handler what looks free; the exclusion constraints decide what is really free.
/// Every database call turns <see cref="PostgresConflicts"/> errors into <see cref="BookingConflictException"/>, not just the commit:
/// the claim can wait on another request's key row, and a wait can end as a deadlock or a lock timeout.
/// </summary>
public sealed partial class PostgresBookingSession : IBookingSession
{
    private readonly SchedulerDbContext _db;
    private readonly IDbContextTransaction _transaction;
    private readonly ILogger _logger;
    private (Guid VehicleId, Guid TechnicianId, Guid BayId)? _toLock;

    public PostgresBookingSession(
        SchedulerDbContext db, IDbContextTransaction transaction, ILogger<PostgresBookingSession>? logger = null)
    {
        _db = db;
        _transaction = transaction;
        _logger = logger ?? NullLogger<PostgresBookingSession>.Instance;
    }

    public Task<IdempotencyClaim> ClaimIdempotencyKeyAsync(
        Guid customerId,
        string key,
        string requestHash,
        DateTimeOffset nowUtc,
        TimeSpan timeToLive,
        CancellationToken ct = default) =>
        Guarded(() => ClaimAsync(customerId, key, requestHash, nowUtc, timeToLive, ct));

    private async Task<IdempotencyClaim> ClaimAsync(
        Guid customerId,
        string key,
        string requestHash,
        DateTimeOffset nowUtc,
        TimeSpan timeToLive,
        CancellationToken ct)
    {
        var expiresAt = nowUtc + timeToLive;

        // An expired row for this key is dead: remove it so the key can be used again.
        await _db.Database.ExecuteSqlAsync($"""
            DELETE FROM idempotency_keys WHERE customer_id = {customerId} AND key = {key} AND expires_at <= {nowUtc}
            """, ct);

        // If another transaction holds the key, this INSERT waits until it commits or rolls back.
        // Committed -> 0 rows inserted (we read its answer); rolled back -> we get the key (HLD §5.1 step 3).
        var inserted = await _db.Database.ExecuteSqlAsync($"""
            INSERT INTO idempotency_keys (customer_id, key, request_hash, created_at, expires_at)
            VALUES ({customerId}, {key}, {requestHash}, {nowUtc}, {expiresAt})
            ON CONFLICT (customer_id, key) DO NOTHING
            """, ct);
        if (inserted == 1)
        {
            return IdempotencyClaim.Claimed;
        }

        var holder = await _db.Database.SqlQuery<IdempotencyRow>($"""
            SELECT request_hash AS "RequestHash", response_body::text AS "ResponseBody"
            FROM idempotency_keys WHERE customer_id = {customerId} AND key = {key}
            """).SingleAsync(ct);

        if (holder.RequestHash != requestHash)
        {
            return IdempotencyClaim.PayloadMismatch;
        }

        // A committed row always has its answer; if not, retry the whole attempt rather than guess.
        return holder.ResponseBody is { } body
            ? IdempotencyClaim.Replay(body)
            : throw new BookingConflictException(BookingConstraints.IdempotencyKey);
    }

    // This transaction holds the key row since the claim, so no other answer can exist (a rival is blocked or already replayed).
    public Task<IdempotencyClaim> RecheckIdempotencyKeyAsync(
        Guid customerId,
        string key,
        string requestHash,
        DateTimeOffset nowUtc,
        CancellationToken ct = default) =>
        Task.FromResult(IdempotencyClaim.Claimed);

    public Task SaveIdempotentResponseAsync(Guid customerId, string key, string responseBody, CancellationToken ct = default) =>
        Guarded(async () =>
        {
            var updated = await _db.Database.ExecuteSqlAsync($"""
                UPDATE idempotency_keys SET status_code = 201, response_body = {responseBody}::jsonb
                WHERE customer_id = {customerId} AND key = {key}
                """, ct);

            // The claim put this row there in the same transaction: anything but exactly one row means the answer a replay
            // needs would be lost, so fail loudly instead of committing a booking nobody can replay.
            return updated == 1
                ? true
                : throw new InvalidOperationException($"Idempotency key row for customer {customerId} was not found (updated {updated} rows).");
        });

    public Task<bool> IsVehicleBusyAsync(Guid vehicleId, TimeSlot slot, CancellationToken ct = default) =>
        Guarded(() => _db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT 1 FROM appointments a
                WHERE a.vehicle_id = {vehicleId}
                  AND a.status = 'Confirmed'
                  AND tstzrange(a.start_utc, a.end_utc, '[)') && tstzrange({slot.Start}, {slot.End}, '[)')
            ) AS "Value"
            """).SingleAsync(ct));

    public Task<IReadOnlyList<TechnicianCandidate>> ListFreeTechniciansAsync(
        Guid dealershipId,
        Guid skillId,
        TimeSlot slot,
        TimeSlot localDay,
        CancellationToken ct = default) =>
        Guarded(async () =>
        {
            // Free qualified technicians with their Confirmed count on the dealership-local day and the number of skills they hold,
            // in one round trip (HLD §5.1 step 4, spec 011).
            var rows = await _db.Database.SqlQuery<TechnicianLoadRow>($"""
                SELECT t.id AS "TechnicianId",
                       (SELECT count(*)::int FROM appointments d
                        WHERE d.technician_id = t.id
                          AND d.dealership_id = t.dealership_id -- lets PostgreSQL range-scan ix_appointments_dealership_start_confirmed (EXPLAIN, finding 003-2)
                          AND d.status = 'Confirmed'
                          AND d.start_utc >= {localDay.Start} AND d.start_utc < {localDay.End}) AS "ConfirmedCount",
                       (SELECT count(*)::int FROM technician_skills k WHERE k.technician_id = t.id) AS "SkillCount"
                FROM technicians t
                JOIN technician_skills ts ON ts.technician_id = t.id AND ts.skill_id = {skillId}
                WHERE t.dealership_id = {dealershipId}
                  AND t.is_active
                  AND NOT EXISTS (
                      SELECT 1 FROM appointments a
                      WHERE a.technician_id = t.id
                        AND a.status = 'Confirmed'
                        AND tstzrange(a.start_utc, a.end_utc, '[)') && tstzrange({slot.Start}, {slot.End}, '[)'))
                ORDER BY t.id
                """).ToListAsync(ct);

            return (IReadOnlyList<TechnicianCandidate>)rows.Select(r => new TechnicianCandidate(r.TechnicianId, r.ConfirmedCount, r.SkillCount)).ToList();
        });

    public Task<IReadOnlyList<Guid>> ListFreeBayIdsAsync(
        Guid dealershipId,
        BayType bayType,
        TimeSlot slot,
        CancellationToken ct = default)
    {
        var type = bayType.ToString();
        return Guarded<IReadOnlyList<Guid>>(async () => await _db.Database.SqlQuery<Guid>($"""
            SELECT b.id AS "Value"
            FROM service_bays b
            WHERE b.dealership_id = {dealershipId}
              AND b.is_active
              AND b.bay_type = {type}
              AND NOT EXISTS (
                  SELECT 1 FROM appointments a
                  WHERE a.service_bay_id = b.id
                    AND a.status = 'Confirmed'
                    AND tstzrange(a.start_utc, a.end_utc, '[)') && tstzrange({slot.Start}, {slot.End}, '[)'))
            ORDER BY b.id
            """).ToListAsync(ct));
    }

    public void Add(Appointment appointment)
    {
        _db.Appointments.Add(appointment.ToRow());
        _toLock = (appointment.VehicleId, appointment.TechnicianId, appointment.ServiceBayId);
    }

    public async Task CommitAsync(CancellationToken ct = default)
    {
        try
        {
            await LockResourcesAsync(ct);
            await _db.SaveChangesAsync(ct);
            await _transaction.CommitAsync(ct);
        }
        catch (Exception ex) when (PostgresConflicts.AsConflict(ex) is { } conflict)
        {
            await TryRollbackAsync();
            _db.ChangeTracker.Clear();
            ReportContention(conflict);
            throw conflict;
        }
    }

    /// <summary>
    /// Queue behind other bookings of the same vehicle, technician or bay BEFORE inserting. Found by the first real run
    /// (review finding C-9): two concurrent inserts that conflict on an exclusion constraint each wait for the other's
    /// in-progress index entry, and PostgreSQL only breaks that cycle after <c>deadlock_timeout</c> (1 s) by killing one
    /// of them (<c>40P01</c>). 16 contenders chained into 40+ s, and each victim spent one of the 3 attempts.
    /// Locking the rows first, always in the order vehicle, technician, bay, makes the contenders wait on a lock instead:
    /// the winner commits, the next one gets the lock, inserts, and the constraint answers <c>23P01</c> at once.
    /// This only improves latency and fairness; the exclusion constraints stay the guarantee.
    /// <c>FOR NO KEY UPDATE</c> does not conflict with the key-share locks that the inserts' foreign-key checks take.
    /// </summary>
    private async Task LockResourcesAsync(CancellationToken ct)
    {
        if (_toLock is not var (vehicleId, technicianId, bayId))
        {
            return;
        }

        await _db.Database.ExecuteSqlAsync($"""
            SELECT 1 FROM vehicles WHERE id = {vehicleId} FOR NO KEY UPDATE;
            SELECT 1 FROM technicians WHERE id = {technicianId} FOR NO KEY UPDATE;
            SELECT 1 FROM service_bays WHERE id = {bayId} FOR NO KEY UPDATE
            """, ct);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            // Disposing an uncommitted transaction rolls it back.
            await _transaction.DisposeAsync();
        }
        finally
        {
            await _db.DisposeAsync();
        }
    }

    /// <summary>The conflict is the answer. A rollback that fails (the connection may be gone) must not replace it; disposing cleans up.</summary>
    private async Task TryRollbackAsync()
    {
        try
        {
            await _transaction.RollbackAsync(CancellationToken.None);
        }
        catch (Exception)
        {
            // Deliberately swallowed, see the summary.
        }
    }

    /// <summary>
    /// A lost race (23P01) is a normal outcome and is not logged here. A deadlock or a lock held past the timeout is retried
    /// too, but means requests are waiting on each other in the database, so each one leaves a Warning (review finding R-2).
    /// No exception is attached: the reason and the SQLSTATE are enough, and nothing of the statement reaches the log.
    /// </summary>
    private void ReportContention(BookingConflictException conflict)
    {
        if (conflict.Constraint is null)
        {
            var sqlState = conflict.LockTimedOut ? PostgresErrorCodes.LockNotAvailable : PostgresErrorCodes.DeadlockDetected;
            LogLockContention(_logger, conflict.Label, sqlState);
        }
    }

    [LoggerMessage(
        EventId = 3001,
        EventName = "BookingLockContention",
        Level = LogLevel.Warning,
        Message = "BookingLockContention: the database gave up on a booking attempt ({Reason}, SQLSTATE {SqlState})")]
    private static partial void LogLockContention(ILogger logger, string reason, string sqlState);

    private async Task<T> Guarded<T>(Func<Task<T>> work)
    {
        try
        {
            return await work();
        }
        catch (Exception ex) when (PostgresConflicts.AsConflict(ex) is { } conflict)
        {
            ReportContention(conflict);
            throw conflict;
        }
    }
}
