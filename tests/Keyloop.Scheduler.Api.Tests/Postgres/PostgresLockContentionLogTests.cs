using Keyloop.Scheduler.Api.Tests.Fixtures;
using Keyloop.Scheduler.Application.Abstractions;
using Keyloop.Scheduler.Application.Abstractions.Booking;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Domain.ValueObjects;
using Keyloop.Scheduler.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Shouldly;
using static Keyloop.Scheduler.Api.Tests.Fixtures.ApiTestHelpers;

namespace Keyloop.Scheduler.Api.Tests.Postgres;

/// <summary>
/// Review finding R-2: a lock held too long (or a deadlock) is retried and may end as a <c>409</c>, which is logged at
/// Information. Something is stuck in the database all the same, so each such give-up leaves exactly one Warning.
/// The sessions come from the real registration (<c>AddInfrastructure</c>), so the wiring of the logger is covered too.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class PostgresLockContentionLogTests(PostgresFixture postgres)
{
    private static readonly TimeSpan Ttl = TimeSpan.FromHours(24);

    private async Task<(ServiceProvider Provider, CapturingLoggerProvider Logs, string ConnectionString)> CreateAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        var logs = new CapturingLoggerProvider();
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddProvider(logs));
        services.AddSingleton<IClock>(new FixedClock(Now));
        services.AddInfrastructure(connectionString);
        return (services.BuildServiceProvider(), logs, connectionString);
    }

    private static Appointment OilChangeOnTheCamry() => new(
        Guid.NewGuid(), Saigon, Customer1, Camry, OilChange,
        Guid.Parse("66666666-6666-6666-6666-666666666661"), Guid.Parse("77777777-7777-7777-7777-777777777701"),
        new TimeSlot(Utc(2), Utc(2, 30)), AppointmentStatus.Confirmed, Now);

    private static List<CapturingLoggerProvider.Entry> Warnings(CapturingLoggerProvider logs) =>
        logs.Entries.Where(e => e.Level >= LogLevel.Warning && e.Category.StartsWith("Keyloop.", StringComparison.Ordinal)).ToList();

    [Fact]
    public async Task CommitAsync_GivingUpOnALockHeldTooLong_LogsOneWarning()
    {
        var (provider, logs, connectionString) = await CreateAsync();
        await using var _ = provider;
        var sessions = provider.GetRequiredService<IBookingSessionFactory>();
        await using var side = new NpgsqlConnection(connectionString);
        await side.OpenAsync();
        await using var holding = await side.BeginTransactionAsync();
        await using (var hold = new NpgsqlCommand($"SELECT 1 FROM vehicles WHERE id = '{Camry}' FOR NO KEY UPDATE", side, holding))
        {
            await hold.ExecuteScalarAsync();
        }

        await using var blocked = await sessions.BeginAsync();
        blocked.Add(OilChangeOnTheCamry());
        await Should.ThrowAsync<BookingConflictException>(() => blocked.CommitAsync()); // the real lock_timeout, 5 s

        var warning = Warnings(logs).ShouldHaveSingleItem();
        warning.Level.ShouldBe(LogLevel.Warning);
        warning.EventId.Name.ShouldBe("BookingLockContention");
        warning.Values["Reason"].ShouldBe("lock_timeout");
        warning.Values["SqlState"].ShouldBe("55P03");
        warning.Exception.ShouldBeNull(); // nothing of the failed statement goes into the log
    }

    [Fact]
    public async Task ClaimAsync_ADeadlockVictim_LogsOneWarning()
    {
        var (provider, logs, connectionString) = await CreateAsync();
        await using var _ = provider;
        var sessions = provider.GetRequiredService<IBookingSessionFactory>();
        await using var a = await sessions.BeginAsync();
        await using var b = await sessions.BeginAsync();
        await a.ClaimIdempotencyKeyAsync(Customer1, "k1", "h", Now, Ttl);
        await b.ClaimIdempotencyKeyAsync(Customer1, "k2", "h", Now, Ttl);

        var aWaits = a.ClaimIdempotencyKeyAsync(Customer1, "k2", "h", Now, Ttl);
        await postgres.WaitUntilBlockedAsync(connectionString, waiters: 1);
        var bWaits = b.ClaimIdempotencyKeyAsync(Customer1, "k1", "h", Now, Ttl);
        await Should.ThrowAsync<BookingConflictException>(() => Task.WhenAll(aWaits, bWaits));

        var warning = Warnings(logs).ShouldHaveSingleItem();
        warning.EventId.Name.ShouldBe("BookingLockContention");
        warning.Values["Reason"].ShouldBe("deadlock");
        warning.Values["SqlState"].ShouldBe("40P01");
    }

    [Fact]
    public async Task CommitAsync_LosingAnOrdinaryRace_LogsNoWarning()
    {
        var (provider, logs, _) = await CreateAsync();
        await using var __ = provider;
        var sessions = provider.GetRequiredService<IBookingSessionFactory>();
        await using (var winner = await sessions.BeginAsync())
        {
            winner.Add(OilChangeOnTheCamry());
            await winner.CommitAsync();
        }

        await using var loser = await sessions.BeginAsync();
        loser.Add(OilChangeOnTheCamry());
        await Should.ThrowAsync<BookingConflictException>(() => loser.CommitAsync()); // 23P01: a normal outcome

        Warnings(logs).ShouldBeEmpty();
    }
}
