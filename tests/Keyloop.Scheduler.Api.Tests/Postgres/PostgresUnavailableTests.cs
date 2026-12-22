using System.Net;
using Keyloop.Scheduler.Api.Tests.Fixtures;
using Keyloop.Scheduler.Application.Abstractions.Booking;
using Keyloop.Scheduler.Infrastructure.Persistence;
using Keyloop.Scheduler.Infrastructure.Persistence.Postgres;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;
using Shouldly;
using Testcontainers.PostgreSql;
using static Keyloop.Scheduler.Api.Tests.Fixtures.ApiTestHelpers;

namespace Keyloop.Scheduler.Api.Tests.Postgres;

/// <summary>
/// Review finding P-3: a database that cannot take the request right now is <c>503</c> with <c>Retry-After</c>, not a
/// <c>500</c>. Each test produces the failure for real: a full pool, PostgreSQL's <c>53300</c>, a stopped server.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class PostgresUnavailableTests(PostgresFixture postgres)
{
    private static SchedulerApiFactory Factory(string connectionString, CapturingLoggerProvider? logs = null) => new()
    {
        ConnectionString = connectionString,
        Clock = new FixedClock(Now),
        ConfigureLogging = logs is null ? null : logging => logging.AddProvider(logs),
    };

    private static async Task ShouldBeServiceUnavailable(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable, body);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        response.Headers.RetryAfter!.Delta.ShouldBe(TimeSpan.FromSeconds(5));
        using var json = await ReadJson(response);
        json.RootElement.GetProperty("code").GetString().ShouldBe("service_unavailable");
        json.RootElement.GetProperty("traceId").GetString().ShouldNotBeNullOrWhiteSpace();
        body.ShouldNotContain("Npgsql");
        body.ShouldNotContain("127.0.0.1");
    }

    [Fact]
    public async Task Request_WhenEveryPooledConnectionStaysBusy_Is503AndTheOutageIsLogged()
    {
        var connectionString = new NpgsqlConnectionStringBuilder(await postgres.CreateDatabaseAsync(seed: false))
        {
            MaxPoolSize = 1,
            Timeout = 1,
        }.ConnectionString;
        var logs = new CapturingLoggerProvider();
        using var factory = Factory(connectionString, logs);
        using var client = factory.CreateClient();
        await using var scope = factory.Services.CreateAsyncScope();
        var holder = scope.ServiceProvider.GetRequiredService<SchedulerDbContext>();
        await holder.Database.OpenConnectionAsync(); // the only connection of the pool

        using var lookup = await client.GetAsync("/v1/dealerships");
        using var booking = await PostBooking(client, Saigon, Customer1, Camry, OilChange, Utc(2));

        await ShouldBeServiceUnavailable(lookup);
        await ShouldBeServiceUnavailable(booking);
        var errors = logs.Entries.Where(e => e.Level >= LogLevel.Error && e.Category.StartsWith("Keyloop.", StringComparison.Ordinal)).ToList();
        errors.Count.ShouldBe(2);
        errors.ShouldAllBe(e => e.EventId.Id == 1903 && e.Exception != null);
    }

    [Fact]
    public async Task Request_WhenPostgresSaysTooManyConnections_Is503()
    {
        var admin = await postgres.CreateDatabaseAsync(seed: false);
        var role = "limited_" + Guid.NewGuid().ToString("N");
        await ExecuteAsync(admin, $"""
            CREATE ROLE {role} LOGIN PASSWORD 'test_only';
            GRANT ALL ON SCHEMA public TO {role};
            GRANT ALL ON ALL TABLES IN SCHEMA public TO {role};
            """);
        try
        {
            var limited = new NpgsqlConnectionStringBuilder(admin) { Username = role, Password = "test_only" }.ConnectionString;
            using var factory = Factory(limited);
            using var client = factory.CreateClient();
            (await client.GetAsync("/v1/dealerships")).StatusCode.ShouldBe(HttpStatusCode.OK);

            await ExecuteAsync(admin, $"ALTER ROLE {role} CONNECTION LIMIT 0");
            NpgsqlConnection.ClearAllPools(); // the next request has to ask the server for a new connection: 53300

            using var response = await client.GetAsync("/v1/dealerships");

            await ShouldBeServiceUnavailable(response);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await ExecuteAsync(admin, $"DROP OWNED BY {role}; DROP ROLE {role};");
        }
    }

    [Fact]
    public async Task Request_WhenTheServerIsStopped_Is503()
    {
        // Its own container, so stopping it cannot disturb any other test.
        await using var container = new PostgreSqlBuilder("postgres:17-alpine").Build();
        await container.StartAsync();
        using var factory = Factory(container.GetConnectionString());
        using var client = factory.CreateClient();
        (await client.GetAsync("/v1/dealerships")).StatusCode.ShouldBe(HttpStatusCode.OK);

        await container.StopAsync();
        using var lookup = await client.GetAsync("/v1/dealerships");
        using var booking = await PostBooking(client, Saigon, Customer1, Camry, OilChange, Utc(2));

        await ShouldBeServiceUnavailable(lookup);
        await ShouldBeServiceUnavailable(booking);
    }

    /// <summary>
    /// Review finding R-1. What a stopped database service looks like inside a Compose network: its name no longer resolves.
    /// The start-up work runs against the real database; every request after it meets the DNS failure.
    /// </summary>
    [Fact]
    public async Task Request_WhenTheDatabaseHostNameDoesNotResolve_Is503()
    {
        var working = await postgres.CreateDatabaseAsync(seed: false);
        var unresolvable = new NpgsqlConnectionStringBuilder(working) { Host = "no-such-host.invalid" }.ConnectionString;
        var logs = new CapturingLoggerProvider();
        using var factory = new SchedulerApiFactory
        {
            ConnectionString = unresolvable,
            Clock = new FixedClock(Now),
            ConfigureLogging = logging => logging.AddProvider(logs),
            ConfigureTestServices = services =>
            {
                services.RemoveAll<DatabaseInitializer>();
                services.AddScoped(_ => new DatabaseInitializer(new Contexts(working)));
            },
        };
        using var client = factory.CreateClient();

        using var lookup = await client.GetAsync("/v1/dealerships");
        using var booking = await PostBooking(client, Saigon, Customer1, Camry, OilChange, Utc(2));
        using var cancel = await client.DeleteAsync($"/v1/appointments/{Guid.NewGuid()}");

        await ShouldBeServiceUnavailable(lookup);
        await ShouldBeServiceUnavailable(booking);
        await ShouldBeServiceUnavailable(cancel);
        var errors = logs.Entries.Where(e => e.Level >= LogLevel.Error && e.Category.StartsWith("Keyloop.", StringComparison.Ordinal)).ToList();
        errors.Count.ShouldBe(3);
        errors.ShouldAllBe(e => e.EventId.Id == 1903);
    }

    /// <summary>
    /// Review finding R-4: the database goes away in the middle of the booking transaction, at the idempotency claim or at
    /// the commit. PostgreSQL itself closes the session's connection (<c>57P01</c>) just before the statement.
    /// </summary>
    [Theory]
    [InlineData(ScriptedBookingSessionFactory.Operations.Claim)]
    [InlineData(ScriptedBookingSessionFactory.Operations.Commit)]
    public async Task Booking_WhenTheConnectionIsClosedInsideTheSession_Is503AndNothingIsStored(string operation)
    {
        var connectionString = await postgres.CreateDatabaseAsync(seed: false);
        var reached = 0;
        using var factory = new SchedulerApiFactory
        {
            ConnectionString = connectionString,
            Clock = new FixedClock(Now),
            Environment = "Development", // seeds the demo data
            ConfigureTestServices = services =>
            {
                services.RemoveAll<IBookingSessionFactory>();
                services.AddScoped<IBookingSessionFactory>(sp => new ScriptedBookingSessionFactory(
                    new PostgresBookingSessionFactory(sp.GetRequiredService<BookingDbContextFactory>()),
                    async (current, _) =>
                    {
                        if (current == operation)
                        {
                            reached++;
                            await ExecuteAsync(connectionString, """
                                SELECT pg_terminate_backend(pid) FROM pg_stat_activity
                                WHERE datname = current_database() AND pid <> pg_backend_pid()
                                """);
                        }
                    }));
            },
        };
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/appointments")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new
            {
                dealershipId = Saigon, customerId = Customer1, vehicleId = Camry, serviceTypeId = OilChange,
                startUtc = "2027-01-12T02:00:00Z",
            }),
        };
        request.Headers.TryAddWithoutValidation("Idempotency-Key", "lost-connection");

        using var response = await client.SendAsync(request);

        reached.ShouldBe(1);
        await ShouldBeServiceUnavailable(response);
        NpgsqlConnection.ClearAllPools(); // the terminated connections
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var stored = new NpgsqlCommand(
            "SELECT (SELECT count(*) FROM appointments) + (SELECT count(*) FROM idempotency_keys)", connection);
        (await stored.ExecuteScalarAsync()).ShouldBe(0L);
    }

    private sealed class Contexts(string connectionString) : IDbContextFactory<SchedulerDbContext>
    {
        public SchedulerDbContext CreateDbContext() => new(new DbContextOptionsBuilder<SchedulerDbContext>()
            .UseNpgsql(connectionString)
            .ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning))
            .Options);
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
