using Keyloop.Scheduler.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Postgres;

/// <summary>Review finding 001-10: a database seeded before spec 011 must get the two General-only technicians on the next start.</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class DatabaseInitializerTests
{
    private const string PhamQuocBao = "66666666-6666-6666-6666-666666666667"; // Saigon, General Service only (spec 011)
    private const string EmmaClarke = "66666666-6666-6666-6666-666666666668"; // London, General Service only
    private const string LeThuHa = "66666666-6666-6666-6666-666666666663";

    private readonly PostgresFixture _postgres;

    public DatabaseInitializerTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    private sealed class Factory(string connectionString) : IDbContextFactory<SchedulerDbContext>
    {
        public SchedulerDbContext CreateDbContext() => new(new DbContextOptionsBuilder<SchedulerDbContext>().UseNpgsql(connectionString).Options);
    }

    private static Task InitializeAsync(string connectionString, bool seed = true) =>
        new DatabaseInitializer(new Factory(connectionString)).InitializeAsync(seed);

    private static async Task<long> Count(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static async Task Run(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task InitializeAsync_OnADatabaseSeededBeforeSpec011_AddsTheMissingTechniciansAndTouchesNothingElse()
    {
        var connectionString = await _postgres.CreateDatabaseAsync(); // full current seed
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        // Turn it into the data set the first release had: no General-only technicians.
        await Run(connection, $"DELETE FROM technician_skills WHERE technician_id IN ('{PhamQuocBao}', '{EmmaClarke}')");
        await Run(connection, $"DELETE FROM technicians WHERE id IN ('{PhamQuocBao}', '{EmmaClarke}')");
        // A developer's local edit of an existing seed row must survive.
        await Run(connection, $"UPDATE technicians SET name = 'Edited locally' WHERE id = '{LeThuHa}'");
        (await Count(connection, "SELECT count(*) FROM technicians")).ShouldBe(6);

        await InitializeAsync(connectionString);

        (await Count(connection, "SELECT count(*) FROM technicians")).ShouldBe(8);
        (await Count(connection, "SELECT count(*) FROM technician_skills")).ShouldBe(14);
        (await Count(connection, $"SELECT count(*) FROM technician_skills WHERE technician_id = '{PhamQuocBao}'")).ShouldBe(1);
        (await Count(connection, $"SELECT count(*) FROM technicians WHERE id = '{LeThuHa}' AND name = 'Edited locally'")).ShouldBe(1);
        (await Count(connection, "SELECT count(*) FROM dealerships")).ShouldBe(2);
    }

    [Fact]
    public async Task InitializeAsync_RunTwiceOnACompleteDatabase_ChangesNothingAndDoesNotFail()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();

        await InitializeAsync(connectionString);
        await InitializeAsync(connectionString);

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        (await Count(connection, "SELECT count(*) FROM technicians")).ShouldBe(8);
        (await Count(connection, "SELECT count(*) FROM service_bays")).ShouldBe(10);
        (await Count(connection, "SELECT count(*) FROM vehicles")).ShouldBe(3);
        (await Count(connection, """SELECT count(*) FROM "__EFMigrationsHistory" """)).ShouldBe(2);
    }

    [Fact]
    public async Task InitializeAsync_WithoutSeed_OnlyAppliesTheMigrations()
    {
        var connectionString = await _postgres.CreateDatabaseAsync(seed: false);

        await InitializeAsync(connectionString, seed: false);

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        (await Count(connection, "SELECT count(*) FROM dealerships")).ShouldBe(0);
        (await Count(connection, """SELECT count(*) FROM "__EFMigrationsHistory" """)).ShouldBe(2);
    }

    /// <summary>
    /// Review finding P-10: two instances starting at the same moment must both come up, with one copy of the data. The
    /// overlap is forced, not hoped for (review finding R-6): the test holds the start-up lock until all six are queued on
    /// it, so an initializer that did not take the lock would fail here every time.
    /// </summary>
    [Theory]
    [InlineData(false)] // the very first start: no schema yet
    [InlineData(true)]  // the schema is there, the demo data is not
    public async Task InitializeAsync_SeveralInstancesStartingAtOnce_AllSucceedAndSeedOnce(bool alreadyMigrated)
    {
        var connectionString = alreadyMigrated
            ? await _postgres.CreateDatabaseAsync(seed: false)
            : await _postgres.CreateEmptyDatabaseAsync();
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await Run(connection, $"SELECT pg_advisory_lock({DatabaseInitializer.StartupLockKey})");

        var instances = Enumerable.Range(0, 6).Select(_ => Task.Run(() => InitializeAsync(connectionString))).ToList();
        await _postgres.WaitUntilBlockedAsync(connectionString, waiters: 6);
        await Run(connection, $"SELECT pg_advisory_unlock({DatabaseInitializer.StartupLockKey})");
        await Task.WhenAll(instances);
        (await Count(connection, "SELECT count(*) FROM dealerships")).ShouldBe(2);
        (await Count(connection, "SELECT count(*) FROM technicians")).ShouldBe(8);
        (await Count(connection, "SELECT count(*) FROM vehicles")).ShouldBe(3);
        (await Count(connection, """SELECT count(*) FROM "__EFMigrationsHistory" """)).ShouldBe(2);
    }

    /// <summary>
    /// Review finding R-7: the start-up lock is released in a <c>finally</c>. When the connection has died, releasing it
    /// cannot reconnect either, and that second error must not replace the one that says why the start failed.
    /// </summary>
    [Fact]
    public async Task InitializeAsync_WhenTheConnectionDiesAndCannotBeReopened_ReportsTheOriginalError()
    {
        var connectionString = await _postgres.CreateDatabaseAsync(seed: false);
        var database = new NpgsqlConnectionStringBuilder(connectionString).Database;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var holding = await connection.BeginTransactionAsync();
        await Run(connection, "LOCK TABLE dealerships IN ACCESS EXCLUSIVE MODE"); // the seed has to wait here

        var start = InitializeAsync(connectionString);
        await _postgres.WaitUntilBlockedAsync(connectionString, waiters: 1);
        var elsewhere = new NpgsqlConnectionStringBuilder(connectionString) { Database = "postgres" }.ConnectionString;
        await using (var admin = new NpgsqlConnection(elsewhere))
        {
            await admin.OpenAsync();
            await Run(admin, $"ALTER DATABASE {database} ALLOW_CONNECTIONS false");
            await Run(admin, $"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{database}' AND pid <> {connection.ProcessID}");
        }

        var error = await Should.ThrowAsync<Exception>(() => start);

        var causes = new List<Exception>();
        for (var cause = error; cause is not null; cause = cause.InnerException)
        {
            causes.Add(cause);
        }

        causes.OfType<PostgresException>().ShouldHaveSingleItem(error.ToString()).SqlState.ShouldBe(PostgresErrorCodes.AdminShutdown);
    }

    /// <summary>
    /// A smoke test only: nothing can be locked in a database that does not exist, so whether the six really race to
    /// create it is left to chance.
    /// </summary>
    [Fact]
    public async Task InitializeAsync_WhenTheDatabaseDoesNotExistYet_SeveralInstancesAllSucceed()
    {
        var builder = new NpgsqlConnectionStringBuilder(await _postgres.CreateEmptyDatabaseAsync());
        builder.Database += "_not_there_yet";

        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(() => InitializeAsync(builder.ConnectionString))));

        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        (await Count(connection, "SELECT count(*) FROM technicians")).ShouldBe(8);
    }
}
