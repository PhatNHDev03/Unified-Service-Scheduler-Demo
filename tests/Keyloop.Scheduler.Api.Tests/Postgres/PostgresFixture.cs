using Keyloop.Scheduler.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Keyloop.Scheduler.Api.Tests.Postgres;

/// <summary>
/// A real PostgreSQL for all integration tests. By default a Testcontainers container (needs Docker). If the
/// environment variable <c>KEYLOOP_TEST_POSTGRES</c> holds a superuser connection string, that server is used instead
/// (for machines without Docker). Each test gets its own empty database, so tests never see each other's rows.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public const string ExternalServerVariable = "KEYLOOP_TEST_POSTGRES";

    private readonly string? _externalServer = Environment.GetEnvironmentVariable(ExternalServerVariable);
    private PostgreSqlContainer? _container;
    private string _adminConnectionString = string.Empty;

    public async Task InitializeAsync()
    {
        if (!string.IsNullOrWhiteSpace(_externalServer))
        {
            _adminConnectionString = _externalServer;
            return;
        }

        // Every test gets its own database, hence its own Npgsql pool. The default max_connections (100) runs out after a
        // few dozen tests (review finding C-1: `53300 too many clients already`), so: a roomier server, plus
        // ClearAllPools in CreateDatabaseAsync.
        _container = new PostgreSqlBuilder("postgres:17-alpine")
            .WithCommand("-c", "max_connections=500")
            .Build();
        await _container.StartAsync();
        _adminConnectionString = _container.GetConnectionString();
    }

    public async Task DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    /// <summary>Creates an empty database, applies the migration and optionally inserts the demo seed. Returns its connection string.</summary>
    public async Task<string> CreateDatabaseAsync(bool seed = true)
    {
        var connectionString = await CreateEmptyDatabaseAsync();

        var options = new DbContextOptionsBuilder<SchedulerDbContext>()
            .UseNpgsql(connectionString)
            .ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning))
            .Options;
        await new DatabaseInitializer(new FixedFactory(options)).InitializeAsync(seed);

        return connectionString;
    }

    /// <summary>A database with nothing in it, not even the schema: what the very first start of the application sees.</summary>
    public async Task<string> CreateEmptyDatabaseAsync()
    {
        // Tests of this collection run one after another, so every pool an earlier test left behind is idle by now.
        // Closing them keeps the server at "one test's worth" of connections instead of growing with the test count.
        NpgsqlConnection.ClearAllPools();

        var name = "t_" + Guid.NewGuid().ToString("N");

        await using (var admin = new NpgsqlConnection(_adminConnectionString))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {name}", admin);
            await create.ExecuteNonQueryAsync();
        }

        return new NpgsqlConnectionStringBuilder(_adminConnectionString) { Database = name }.ConnectionString;
    }

    /// <summary>Server connections currently open to the per-test databases (their names start with <c>t_</c>).</summary>
    public async Task<long> CountTestDatabaseConnectionsAsync()
    {
        await using var admin = new NpgsqlConnection(_adminConnectionString);
        await admin.OpenAsync();
        await using var count = new NpgsqlCommand(
            "SELECT count(*) FROM pg_stat_activity WHERE datname LIKE 't\\_%' AND pid <> pg_backend_pid()", admin);
        return (long)(await count.ExecuteScalarAsync())!;
    }

    /// <summary>
    /// Returns once at least <paramref name="waiters"/> backends of that database wait for a lock. Polls the server's own
    /// view (<c>pg_stat_activity</c>), so a test knows a request really is blocked instead of sleeping and hoping.
    /// </summary>
    public async Task WaitUntilBlockedAsync(string databaseConnectionString, int waiters, TimeSpan? timeout = null)
    {
        var database = new NpgsqlConnectionStringBuilder(databaseConnectionString).Database;
        var deadline = DateTimeOffset.UtcNow + (timeout ?? TimeSpan.FromSeconds(20));
        await using var admin = new NpgsqlConnection(_adminConnectionString);
        await admin.OpenAsync();
        while (true)
        {
            await using var count = new NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE datname = @db AND wait_event_type = 'Lock'", admin);
            count.Parameters.AddWithValue("db", database!);
            if ((long)(await count.ExecuteScalarAsync())! >= waiters)
            {
                return;
            }

            if (DateTimeOffset.UtcNow > deadline)
            {
                throw new TimeoutException($"No {waiters} lock waiter(s) appeared in {database}.");
            }

            await Task.Delay(20);
        }
    }

    private sealed class FixedFactory : IDbContextFactory<SchedulerDbContext>
    {
        private readonly DbContextOptions<SchedulerDbContext> _options;

        public FixedFactory(DbContextOptions<SchedulerDbContext> options)
        {
            _options = options;
        }

        public SchedulerDbContext CreateDbContext() => new(_options);
    }
}

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
