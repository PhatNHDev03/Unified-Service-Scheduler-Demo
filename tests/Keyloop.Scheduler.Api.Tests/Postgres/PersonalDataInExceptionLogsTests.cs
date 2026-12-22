using System.Net;
using Keyloop.Scheduler.Api.Tests.Fixtures;
using Keyloop.Scheduler.Infrastructure.Mock;
using Microsoft.Extensions.Logging;
using Npgsql;
using Shouldly;
using static Keyloop.Scheduler.Api.Tests.Fixtures.ApiTestHelpers;

namespace Keyloop.Scheduler.Api.Tests.Postgres;

/// <summary>
/// Review finding 006-L5: an exception is logged with its full text, and PostgreSQL can put row values into the error
/// detail. Npgsql hides that detail unless the connection string says <c>Include Error Detail=true</c>, so these tests say
/// exactly that: names, e-mail addresses, phone numbers and VINs must still not reach the log or the crash output.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class PersonalDataInExceptionLogsTests(PostgresFixture postgres)
{
    private static List<string> PersonalData() => MockSeedData.CreateCustomers()
        .SelectMany(c => new[] { c.Name, c.Email, c.Phone })
        .Concat(MockSeedData.CreateVehicles().Select(v => v.Vin))
        .ToList();

    private static string WithErrorDetail(string connectionString) =>
        new NpgsqlConnectionStringBuilder(connectionString) { IncludeErrorDetail = true }.ConnectionString;

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static void ShouldContainNoPersonalData(string text)
    {
        foreach (var value in PersonalData())
        {
            text.ShouldNotContain(value, Case.Insensitive);
        }
    }

    private static string Everything(CapturingLoggerProvider logs) => string.Join(
        Environment.NewLine,
        logs.Entries.Select(e => $"{e.Message} {string.Join(" ", e.Values.Select(v => $"{v.Key}={v.Value}"))} {e.Exception}"));

    [Fact]
    public async Task Request_FailingOnAnErrorThatCarriesRowValues_LogsNoPersonalData()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        // Stands for any database error whose detail quotes a row: this one quotes the customer of the booking.
        await ExecuteAsync(connectionString, """
            CREATE FUNCTION refuse() RETURNS trigger LANGUAGE plpgsql AS $body$
            BEGIN
                RAISE EXCEPTION 'refused by the test' USING DETAIL =
                    (SELECT concat_ws(', ', name, email, phone) FROM customers WHERE id = NEW.customer_id);
            END $body$;
            CREATE TRIGGER refuse BEFORE INSERT ON appointments FOR EACH ROW EXECUTE FUNCTION refuse();
            """);
        var logs = new CapturingLoggerProvider();
        using var factory = new SchedulerApiFactory
        {
            ConnectionString = WithErrorDetail(connectionString),
            Clock = new FixedClock(Now),
            ConfigureLogging = logging => logging.AddProvider(logs),
        };
        using var client = factory.CreateClient();

        using var response = await PostBooking(client, Saigon, Customer1, Camry, OilChange, Utc(2));

        response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        logs.Entries.Where(e => e.EventId.Name == "UnhandledException").ShouldHaveSingleItem()
            .Exception!.ToString().ShouldContain("refused by the test"); // the cause is still there to debug with
        ShouldContainNoPersonalData(Everything(logs));
    }

    [Fact]
    public async Task Startup_FailingOnADuplicateVin_PutsNoPersonalDataInTheErrorOrTheLog()
    {
        var connectionString = await postgres.CreateDatabaseAsync(seed: false);
        var customer = MockSeedData.CreateCustomers().First();
        var vehicle = MockSeedData.CreateVehicles().First(v => v.CustomerId == customer.Id);
        // Someone's own row already holds a VIN of the demo data (review finding P-10): the seed cannot be inserted.
        await ExecuteAsync(connectionString, $"""
            INSERT INTO customers (id, name, email, phone) VALUES ('{customer.Id}', 'Existing', 'existing@example.test', '000');
            INSERT INTO vehicles (id, customer_id, vin, make, model, year)
            VALUES (gen_random_uuid(), '{customer.Id}', '{vehicle.Vin}', 'Make', 'Model', 2020);
            """);
        var logs = new CapturingLoggerProvider();
        using var factory = new SchedulerApiFactory
        {
            ConnectionString = WithErrorDetail(connectionString),
            Environment = "Development", // only Development seeds
            ConfigureLogging = logging => logging.AddProvider(logs),
        };

        var error = Should.Throw<Exception>(() => factory.CreateClient());

        error.ToString().ShouldContain("23505");
        ShouldContainNoPersonalData(error.ToString());
        ShouldContainNoPersonalData(Everything(logs));
    }
}
