using Keyloop.Scheduler.Api.Extensions;
using Keyloop.Scheduler.Application.Abstractions;
using Keyloop.Scheduler.Infrastructure.Persistence;
using Keyloop.Scheduler.Infrastructure.Persistence.Postgres;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Shouldly;
using Testcontainers.PostgreSql;

namespace Keyloop.Scheduler.Api.Tests.Postgres;

/// <summary>Spec 006: <c>/health/ready</c> goes 503 when PostgreSQL cannot be reached or does not answer.</summary>
public sealed class DatabaseReadyHealthCheckTests
{
    private sealed class Factory(string connectionString) : IDbContextFactory<SchedulerDbContext>
    {
        public SchedulerDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<SchedulerDbContext>().UseNpgsql(connectionString).Options);
    }

    private sealed class StuckProbe : IDatabaseProbe
    {
        // Ignores its token on purpose: the check must still give up by itself.
        public Task PingAsync(CancellationToken ct = default) => new TaskCompletionSource().Task;
    }

    private static Task<HealthCheckResult> Check(IDatabaseProbe probe)
    {
        var check = new DatabaseReadyHealthCheck(probe);
        var context = new HealthCheckContext
        {
            Registration = new HealthCheckRegistration("database", check, failureStatus: null, tags: null),
        };
        return check.CheckHealthAsync(context);
    }

    private static Task<HealthCheckResult> Check(string connectionString) =>
        Check(new PostgresDatabaseProbe(new Factory(connectionString)));

    private static readonly TimeSpan Margin = TimeSpan.FromSeconds(2);

    [Fact]
    public async Task CheckHealthAsync_NothingListeningOnThePort_IsUnhealthy()
    {
        // Port 1 has no PostgreSQL: the failure path without Docker.
        var result = await Check("Host=127.0.0.1;Port=1;Database=x;Username=x;Password=x;Timeout=2;Command Timeout=2");

        result.Status.ShouldBe(HealthStatus.Unhealthy);
    }

    [Fact]
    public async Task CheckHealthAsync_ANonRoutableAddress_IsUnhealthyWhenTheTimeoutEnds_NotWhenTheDriverGivesUp()
    {
        var started = DateTimeOffset.UtcNow;

        // 10.255.255.1 swallows the connection attempt. The connect timeout is left at Npgsql's 15 s on purpose:
        // only our own 3 s limit can end this quickly.
        var result = await Check("Host=10.255.255.1;Port=5432;Database=x;Username=x;Password=x");

        result.Status.ShouldBe(HealthStatus.Unhealthy);
        (DateTimeOffset.UtcNow - started).ShouldBeLessThan(DatabaseReadyHealthCheck.Timeout + Margin);
    }

    [Fact]
    public async Task CheckHealthAsync_AProbeThatNeverAnswersAndIgnoresItsToken_IsUnhealthyWithinTheTimeout()
    {
        var started = DateTimeOffset.UtcNow;

        var result = await Check(new StuckProbe());

        result.Status.ShouldBe(HealthStatus.Unhealthy);
        (DateTimeOffset.UtcNow - started).ShouldBeLessThan(DatabaseReadyHealthCheck.Timeout + Margin);
        (DateTimeOffset.UtcNow - started).ShouldBeGreaterThanOrEqualTo(DatabaseReadyHealthCheck.Timeout - TimeSpan.FromMilliseconds(200));
    }

    [Collection(PostgresCollection.Name)]
    [Trait("Category", "Docker")]
    public sealed class WithADatabase(PostgresFixture postgres)
    {
        [Fact]
        public async Task CheckHealthAsync_ReachableDatabase_IsHealthy()
        {
            var result = await Check(await postgres.CreateDatabaseAsync(seed: false));

            result.Status.ShouldBe(HealthStatus.Healthy);
        }

        [Fact]
        public async Task CheckHealthAsync_AStoppedDatabase_IsUnhealthy_AndAPausedOneToo_WithinTheTimeout()
        {
            // Its own container, so stopping it cannot disturb any other test.
            await using var container = new PostgreSqlBuilder("postgres:17-alpine").Build();
            await container.StartAsync();
            var connectionString = container.GetConnectionString();
            (await Check(connectionString)).Status.ShouldBe(HealthStatus.Healthy);

            // Paused: the port still accepts connections but nothing answers. Opening a connection alone would not notice.
            await container.PauseAsync();
            var started = DateTimeOffset.UtcNow;
            var paused = await Check(connectionString);
            var pausedFor = DateTimeOffset.UtcNow - started;
            await container.UnpauseAsync();

            await container.StopAsync();
            var stopped = await Check(connectionString);

            paused.Status.ShouldBe(HealthStatus.Unhealthy);
            pausedFor.ShouldBeLessThan(DatabaseReadyHealthCheck.Timeout + Margin);
            stopped.Status.ShouldBe(HealthStatus.Unhealthy);
        }
    }
}
