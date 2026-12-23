using Npgsql;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Postgres;

/// <summary>Review finding C-1: one database per test must not mean one lingering connection pool per test.</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class PostgresFixtureTests
{
    private readonly PostgresFixture _postgres;

    public PostgresFixtureTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    [Fact]
    public async Task CreateDatabaseAsync_AfterManyUsedDatabases_LeavesNoIdleConnectionOfTheEarlierOnes()
    {
        for (var i = 0; i < 40; i++)
        {
            // Open and close like a finished test: the connection goes back to that database's own pool and stays idle.
            await using var connection = new NpgsqlConnection(await _postgres.CreateDatabaseAsync(seed: false));
            await connection.OpenAsync();
        }

        // The next test's setup clears the pools of everything before it.
        await _postgres.CreateDatabaseAsync(seed: false);

        // Without ClearAllPools the 40 finished databases would still hold a connection each.
        (await _postgres.CountTestDatabaseConnectionsAsync()).ShouldBeLessThan(10);
    }
}
