using Keyloop.Scheduler.Application.Abstractions.Booking;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Domain.ValueObjects;
using Keyloop.Scheduler.Infrastructure.Persistence;
using Keyloop.Scheduler.Infrastructure.Persistence.Postgres;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Postgres;

/// <summary>
/// What the booking session does when PostgreSQL itself misbehaves (review findings C-4, C-8, 005-7). These tests need no
/// Docker: the failures are scripted or aimed at an address nobody listens on.
/// </summary>
public sealed class PostgresSessionFailureTests
{
    private static PostgresException Pg(string sqlState, string? constraint = null) =>
        new("scripted failure", "ERROR", "ERROR", sqlState, constraintName: constraint);

    private static SchedulerDbContext DeadContext(string connectionString = "Host=127.0.0.1;Port=1;Database=x;Username=x;Password=x;Timeout=2") =>
        new(new DbContextOptionsBuilder<SchedulerDbContext>().UseNpgsql(connectionString).Options);

    private sealed class FixedFactory(SchedulerDbContext context) : IDbContextFactory<SchedulerDbContext>
    {
        public SchedulerDbContext CreateDbContext() => context;
    }

    /// <summary>A transaction whose commit fails like PostgreSQL would, and whose rollback fails like a dead connection would.</summary>
    private sealed class FailingTransaction(Exception commitFailure, Exception? rollbackFailure) : IDbContextTransaction
    {
        public Guid TransactionId { get; } = Guid.NewGuid();

        public bool RollbackAttempted { get; private set; }

        public void Commit() => throw commitFailure;

        public Task CommitAsync(CancellationToken cancellationToken = default) => Task.FromException(commitFailure);

        public void Rollback() => RollbackAttempted = true;

        public Task RollbackAsync(CancellationToken cancellationToken = default)
        {
            RollbackAttempted = true;
            return rollbackFailure is null ? Task.CompletedTask : Task.FromException(rollbackFailure);
        }

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task BeginAsync_WhenTheTransactionCannotStart_DisposesTheDbContext()
    {
        using var context = DeadContext();
        var sessions = new PostgresBookingSessionFactory(new FixedFactory(context));

        await Should.ThrowAsync<Exception>(() => sessions.BeginAsync());

        // A context that was handed back to nobody must not stay open (it would keep its pooled connection state alive).
        Should.Throw<ObjectDisposedException>(() => context.Database.GetConnectionString());
    }

    [Theory]
    [InlineData("23P01", "ex_bay_no_overlap")]
    [InlineData("40P01", null)]
    [InlineData("55P03", null)]
    public async Task CommitAsync_WhenTheRollbackItselfFails_StillReportsTheConflict(string sqlState, string? constraint)
    {
        using var context = DeadContext();
        var transaction = new FailingTransaction(Pg(sqlState, constraint), rollbackFailure: new InvalidOperationException("connection is dead"));
        await using var session = new PostgresBookingSession(context, transaction);

        var thrown = await Should.ThrowAsync<BookingConflictException>(() => session.CommitAsync());

        transaction.RollbackAttempted.ShouldBeTrue();
        thrown.Constraint.ShouldBe(constraint);
    }

    [Fact]
    public async Task CommitAsync_WithAnUnrelatedPostgresError_IsNotMistakenForAConflict()
    {
        using var context = DeadContext();
        var transaction = new FailingTransaction(Pg("23505", "pk_idempotency_keys"), rollbackFailure: null);
        await using var session = new PostgresBookingSession(context, transaction);

        // 23505 (unique violation) is not a lost race: it must stay a loud failure, not become a silent retry.
        await Should.ThrowAsync<PostgresException>(() => session.CommitAsync());
    }

    [Theory]
    [InlineData("23P01", "ex_technician_no_overlap", true)]
    [InlineData("40P01", null, true)]
    [InlineData("55P03", null, true)]
    [InlineData("23505", "pk_idempotency_keys", false)]
    [InlineData("57014", null, false)]
    public void AsConflict_RecognisesTheThreeLostRaceCodesEvenWhenWrapped(string sqlState, string? constraint, bool isConflict)
    {
        var wrapped = new DbUpdateException("outer", new InvalidOperationException("middle", Pg(sqlState, constraint)));

        var conflict = PostgresConflicts.AsConflict(wrapped);

        (conflict is not null).ShouldBe(isConflict);
        conflict?.Constraint.ShouldBe(sqlState == "23P01" ? constraint : null);
        conflict?.InnerException.ShouldBe(wrapped);
    }

    [Fact]
    public void AsConflict_AnExceptionWithoutAPostgresCause_IsNotAConflict() =>
        PostgresConflicts.AsConflict(new TimeoutException()).ShouldBeNull();
}

[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class PostgresSessionLockingTests
{
    private static readonly Guid Customer1 = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly DateTimeOffset Now = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Ttl = TimeSpan.FromHours(24);

    private readonly PostgresFixture _postgres;

    public PostgresSessionLockingTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    private async Task<(IBookingSessionFactory Sessions, string ConnectionString)> CreateAsync(TimeSpan? lockTimeout = null)
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        var options = new DbContextOptionsBuilder<SchedulerDbContext>().UseNpgsql(connectionString).Options;
        return (new PostgresBookingSessionFactory(new Factory(options), lockTimeout), connectionString);
    }

    private sealed class Factory(DbContextOptions<SchedulerDbContext> options) : IDbContextFactory<SchedulerDbContext>
    {
        public SchedulerDbContext CreateDbContext() => new(options);
    }

    private static async Task<object> Settle(Task<IdempotencyClaim> claim)
    {
        try
        {
            return await claim;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    [Fact]
    public async Task ClaimIdempotencyKeyAsync_ADeadlockBetweenTwoSessions_BecomesABookingConflictForExactlyOneOfThem()
    {
        var (sessions, connectionString) = await CreateAsync();
        await using var a = await sessions.BeginAsync();
        await using var b = await sessions.BeginAsync();
        await a.ClaimIdempotencyKeyAsync(Customer1, "k1", "h", Now, Ttl);
        await b.ClaimIdempotencyKeyAsync(Customer1, "k2", "h", Now, Ttl);

        // a waits for b's key; then b waits for a's key: a cycle. PostgreSQL breaks it after deadlock_timeout (1 s).
        var aWaits = Settle(a.ClaimIdempotencyKeyAsync(Customer1, "k2", "h", Now, Ttl));
        await _postgres.WaitUntilBlockedAsync(connectionString, waiters: 1);
        var bWaits = Settle(b.ClaimIdempotencyKeyAsync(Customer1, "k1", "h", Now, Ttl));
        var outcomes = await Task.WhenAll(aWaits, bWaits);

        // Before the fix the victim surfaced as a raw PostgresException (a 500); it must be a retryable conflict.
        outcomes.OfType<BookingConflictException>().ShouldHaveSingleItem().Constraint.ShouldBeNull();
        outcomes.OfType<IdempotencyClaim>().ShouldHaveSingleItem().Outcome.ShouldBe(IdempotencyOutcome.Claimed);
        outcomes.Length.ShouldBe(2);
    }

    [Fact]
    public async Task ClaimIdempotencyKeyAsync_WaitingLongerThanTheLockTimeout_BecomesABookingConflict()
    {
        var (sessions, _) = await CreateAsync(lockTimeout: TimeSpan.FromMilliseconds(300));
        await using var holder = await sessions.BeginAsync();
        await using var waiter = await sessions.BeginAsync();
        await holder.ClaimIdempotencyKeyAsync(Customer1, "k", "h", Now, Ttl);

        var thrown = await Should.ThrowAsync<BookingConflictException>(
            () => waiter.ClaimIdempotencyKeyAsync(Customer1, "k", "h", Now, Ttl));

        thrown.Constraint.ShouldBeNull();
        thrown.InnerException.ShouldBeOfType<PostgresException>().SqlState.ShouldBe("55P03");
    }

    [Fact]
    public async Task ClaimIdempotencyKeyAsync_ADuplicateWhileTheFirstIsInFlight_BlocksThenReplaysItsStoredAnswer()
    {
        var (sessions, connectionString) = await CreateAsync();
        await using var first = await sessions.BeginAsync();
        await using var duplicate = await sessions.BeginAsync();
        (await first.ClaimIdempotencyKeyAsync(Customer1, "k", "h", Now, Ttl)).Outcome.ShouldBe(IdempotencyOutcome.Claimed);

        var duplicateClaim = duplicate.ClaimIdempotencyKeyAsync(Customer1, "k", "h", Now, Ttl);
        await _postgres.WaitUntilBlockedAsync(connectionString, waiters: 1);
        duplicateClaim.IsCompleted.ShouldBeFalse("the duplicate must wait for the first transaction, not guess");

        await first.SaveIdempotentResponseAsync(Customer1, "k", """{"answer":42}""");
        await first.CommitAsync();
        var claim = await duplicateClaim;

        claim.Outcome.ShouldBe(IdempotencyOutcome.Replay);
        System.Text.Json.JsonDocument.Parse(claim.StoredResponse!).RootElement.GetProperty("answer").GetInt32().ShouldBe(42);
    }

    [Fact]
    public async Task ClaimIdempotencyKeyAsync_ADuplicateWhoseFirstRollsBack_GetsTheKey()
    {
        var (sessions, connectionString) = await CreateAsync();
        var first = await sessions.BeginAsync();
        await using var duplicate = await sessions.BeginAsync();
        await first.ClaimIdempotencyKeyAsync(Customer1, "k", "h", Now, Ttl);

        var duplicateClaim = duplicate.ClaimIdempotencyKeyAsync(Customer1, "k", "h", Now, Ttl);
        await _postgres.WaitUntilBlockedAsync(connectionString, waiters: 1);
        await first.DisposeAsync(); // never committed: the 409 / failure path

        (await duplicateClaim).Outcome.ShouldBe(IdempotencyOutcome.Claimed);
    }

    [Fact]
    public async Task ClaimIdempotencyKeyAsync_AnExpiredRowIsReplacedAndAFreshOneWithAnotherPayloadIsRefused()
    {
        var (sessions, _) = await CreateAsync();
        await using (var first = await sessions.BeginAsync())
        {
            await first.ClaimIdempotencyKeyAsync(Customer1, "k", "old", Now, Ttl);
            await first.SaveIdempotentResponseAsync(Customer1, "k", "{}");
            await first.CommitAsync();
        }

        await using (var stillFresh = await sessions.BeginAsync())
        {
            var claim = await stillFresh.ClaimIdempotencyKeyAsync(Customer1, "k", "new", Now + Ttl - TimeSpan.FromTicks(10), Ttl);
            claim.Outcome.ShouldBe(IdempotencyOutcome.PayloadMismatch);
        }

        await using var expired = await sessions.BeginAsync();
        (await expired.ClaimIdempotencyKeyAsync(Customer1, "k", "new", Now + Ttl, Ttl)).Outcome.ShouldBe(IdempotencyOutcome.Claimed);
    }

    /// <summary>
    /// Review finding P-5: each of the three row locks, on its own and deterministically. A side connection holds the lock the
    /// booking needs; the inserts' own foreign-key checks (key-share) do not conflict with it, so only the explicit lock can
    /// make the booking wait.
    /// </summary>
    [Theory]
    [InlineData("vehicles", "33333333-3333-3333-3333-333333333333")]
    [InlineData("technicians", "66666666-6666-6666-6666-666666666661")]
    [InlineData("service_bays", "77777777-7777-7777-7777-777777777701")]
    public async Task CommitAsync_WhileAnotherTransactionLocksTheRow_GivesUpAfterTheLockTimeoutAndSucceedsOnceReleased(
        string table, string id)
    {
        var (sessions, connectionString) = await CreateAsync(lockTimeout: TimeSpan.FromMilliseconds(300));
        await using var side = new NpgsqlConnection(connectionString);
        await side.OpenAsync();
        await using var holding = await side.BeginTransactionAsync();
        await using (var hold = new NpgsqlCommand($"SELECT 1 FROM {table} WHERE id = '{id}' FOR NO KEY UPDATE", side, holding))
        {
            (await hold.ExecuteScalarAsync()).ShouldBe(1);
        }

        var appointment = new Appointment(
            Guid.NewGuid(), Guid.Parse("11111111-1111-1111-1111-111111111111"), Customer1,
            Guid.Parse("33333333-3333-3333-3333-333333333333"), Guid.Parse("44444444-4444-4444-4444-444444444444"),
            Guid.Parse("66666666-6666-6666-6666-666666666661"), Guid.Parse("77777777-7777-7777-7777-777777777701"),
            new TimeSlot(Now.AddDays(11), Now.AddDays(11).AddMinutes(30)), AppointmentStatus.Confirmed, Now);

        await using (var blocked = await sessions.BeginAsync())
        {
            blocked.Add(appointment);
            var thrown = await Should.ThrowAsync<BookingConflictException>(() => blocked.CommitAsync());
            thrown.Label.ShouldBe("lock_timeout");
            thrown.Constraint.ShouldBeNull();
            thrown.InnerException.ShouldBeOfType<PostgresException>().SqlState.ShouldBe("55P03");
        }

        await holding.RollbackAsync();
        await using (var free = await sessions.BeginAsync())
        {
            free.Add(appointment);
            await free.CommitAsync();
        }

        await using var count = new NpgsqlCommand("SELECT count(*) FROM appointments", side);
        (await count.ExecuteScalarAsync()).ShouldBe(1L);
    }

    [Fact]
    public async Task SaveIdempotentResponseAsync_ForAKeyThisSessionNeverClaimed_FailsLoudly()
    {
        var (sessions, _) = await CreateAsync();
        await using var session = await sessions.BeginAsync();

        // Silently updating zero rows would lose the answer a replay needs.
        await Should.ThrowAsync<InvalidOperationException>(() => session.SaveIdempotentResponseAsync(Customer1, "never-claimed", "{}"));
    }
}
