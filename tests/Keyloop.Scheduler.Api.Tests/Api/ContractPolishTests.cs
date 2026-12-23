using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Keyloop.Scheduler.Api.Tests.Fixtures;
using Microsoft.Extensions.Logging;
using Shouldly;
using static Keyloop.Scheduler.Api.Tests.Fixtures.ApiTestHelpers;

namespace Keyloop.Scheduler.Api.Tests.Api;

/// <summary>QA-L9 and audit 010-10: small contract details of the booking request and response.</summary>
public sealed partial class ContractPolishTests
{
    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,3})?Z$")]
    private static partial Regex InstantWithAtMostMilliseconds();

    private static string Json(string startUtc) =>
        $$"""{"dealershipId":"{{Saigon}}","customerId":"{{Customer1}}","vehicleId":"{{Camry}}","serviceTypeId":"{{OilChange}}","startUtc":{{startUtc}}}""";

    [Fact]
    public async Task Post_ClockWithSubMillisecondTicks_ReportsEveryInstantWithAtMostMillisecondsOnTheFirstAndTheReplay()
    {
        using var factory = new SchedulerApiFactory { Clock = new FixedClock(Now.AddTicks(1_234_567)) };
        using var client = factory.CreateClient();

        using var first = await PostBooking(client, Saigon, Customer1, Camry, OilChange, Utc(2));
        using var firstBody = await ReadJson(first);
        using var get = await client.GetAsync(first.Headers.Location);
        using var getBody = await ReadJson(get);

        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        foreach (var body in new[] { firstBody, getBody })
        {
            foreach (var field in new[] { "startUtc", "endUtc", "createdAtUtc" })
            {
                InstantWithAtMostMilliseconds().IsMatch(body.RootElement.GetProperty(field).GetString()!).ShouldBeTrue(field);
            }
        }

        firstBody.RootElement.GetProperty("createdAtUtc").GetString().ShouldBe("2027-01-01T00:00:00.123Z");
        getBody.RootElement.GetProperty("createdAtUtc").GetString().ShouldBe("2027-01-01T00:00:00.123Z");
    }

    [Fact]
    public async Task Post_UnparsableStartUtcTogetherWithMissingFields_ListsStartUtcAsWellAsTheMissingIds()
    {
        using var factory = new SchedulerApiFactory { Clock = new FixedClock(Now) };
        using var client = factory.CreateClient();

        using var response = await client.PostAsync("/v1/appointments", new StringContent("""{"startUtc":"tomorrow"}""", System.Text.Encoding.UTF8, "application/json"));
        using var problem = await ReadJson(response);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        problem.RootElement.GetProperty("errors").EnumerateObject().Select(p => p.Name)
            .ShouldBe(["dealershipId", "customerId", "vehicleId", "serviceTypeId", "startUtc"], ignoreOrder: true);
        problem.RootElement.GetProperty("errors").GetProperty("startUtc")[0].GetString()!.ShouldNotContain("tomorrow");
    }

    [Fact]
    public async Task Post_BadStartUtcAndBadIdempotencyKey_ReportsStartUtcFirst()
    {
        using var factory = new SchedulerApiFactory { Clock = new FixedClock(Now) };
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/appointments")
        {
            Content = new StringContent(Json("\"tomorrow\""), System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("Idempotency-Key", " padded ");

        using var response = await client.SendAsync(request);
        using var problem = await ReadJson(response);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        problem.RootElement.GetProperty("code").GetString().ShouldBe("validation_failed");
        problem.RootElement.GetProperty("errors").EnumerateObject().Select(p => p.Name).ShouldBe(["startUtc"]);
    }

    [Fact]
    public async Task Post_RejectedBooking_LogsStartUtcAsAnInvariantIsoStringWhateverTheCulture()
    {
        var logs = new CapturingLoggerProvider();
        using var factory = new SchedulerApiFactory
        {
            Clock = new FixedClock(Now),
            ConfigureLogging = l => l.AddProvider(logs),
        };
        using var client = factory.CreateClient();
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("vi-VN");
        try
        {
            (await PostBooking(client, Saigon, Customer1, Camry, OilChange, Utc(2))).Dispose();
            using var conflict = await PostBooking(client, Saigon, Customer1, Camry, OilChange, Utc(2, 15));
            conflict.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }

        var entry = logs.Entries.Where(e => e.EventId.Name == "BookingRejected").ShouldHaveSingleItem();
        entry.Values["StartUtc"].ShouldBe("2027-01-12T02:15:00.0000000Z");
        entry.Message.ShouldContain("2027-01-12T02:15:00.0000000Z");
    }
}
