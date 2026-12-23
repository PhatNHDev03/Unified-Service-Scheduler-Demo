using System.Net;
using System.Net.Http.Json;
using Keyloop.Scheduler.Api.Tests.Fixtures;
using Keyloop.Scheduler.Infrastructure.Mock;
using Shouldly;
using static Keyloop.Scheduler.Api.Tests.Fixtures.ApiTestHelpers;

namespace Keyloop.Scheduler.Api.Tests.Api;

/// <summary>Spec 005: <c>Idempotency-Key</c> on <c>POST /v1/appointments</c>.</summary>
public sealed class IdempotentBookingContractTests
{
    private static SchedulerApiFactory Factory(FixedClock? clock = null, InMemorySchedulerStore? store = null) =>
        store is null
            ? new SchedulerApiFactory { Clock = clock ?? new FixedClock(Now) }
            : new SchedulerApiFactory(store) { Clock = clock ?? new FixedClock(Now) };

    private static async Task<HttpResponseMessage> Post(
        HttpClient client,
        string? key,
        Guid? vehicle = null,
        Guid? customer = null,
        string startUtc = "2027-01-12T02:00:00Z",
        Guid? service = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/appointments")
        {
            Content = JsonContent.Create(new
            {
                dealershipId = Saigon,
                customerId = customer ?? Customer1,
                vehicleId = vehicle ?? Camry,
                serviceTypeId = service ?? OilChange,
                startUtc,
            }),
        };
        if (key is not null)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
        }

        return await client.SendAsync(request);
    }

    [Fact]
    public async Task Post_ParallelDuplicatesForAServiceWithOneTechnicianAndOneBay_AllGetTheSameAppointment()
    {
        // Brake Service: one qualified technician and one Lift bay at Saigon, so any duplicate that loses the race would
        // otherwise see "no technician free" for resources its own twin just took.
        using var factory = Factory();
        using var client = factory.CreateClient();

        var responses = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(() => Post(client, "brake-parallel", service: BrakeService))));
        var bodies = await Task.WhenAll(responses.Select(r => r.Content.ReadAsStringAsync()));

        responses.Select(r => (int)r.StatusCode).Distinct().ShouldBe([201]);
        bodies.Distinct().Count().ShouldBe(1);
        factory.Services.GetService(typeof(InMemorySchedulerStore)).ShouldBeOfType<InMemorySchedulerStore>()
            .SnapshotAppointments().Count.ShouldBe(1);
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    [Fact]
    public async Task Post_SameKeySameBody_ReplaysTheFirstResponseAndBooksOnce()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var first = await Post(client, "k-1");
        using var second = await Post(client, "k-1");

        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        second.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await second.Content.ReadAsStringAsync()).ShouldBe(await first.Content.ReadAsStringAsync());
        second.Headers.Location.ShouldBe(first.Headers.Location);
        factory.Services.GetService(typeof(InMemorySchedulerStore)).ShouldBeOfType<InMemorySchedulerStore>()
            .SnapshotAppointments().Count.ShouldBe(1);
    }

    [Fact]
    public async Task Post_ReplayDoesNotUseUpAnotherTechnicianOrBay()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var first = await Post(client, "k-1");
        using var second = await Post(client, "k-1");
        // A different vehicle at the same time must still find the second technician and bay free.
        using var other = await Post(client, null, vehicle: CrV);

        other.StatusCode.ShouldBe(HttpStatusCode.Created);
        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        second.StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Post_SameKeyDifferentBody_Returns422AndBooksNothingNew()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();
        using var first = await Post(client, "k-1");

        using var second = await Post(client, "k-1", startUtc: "2027-01-12T03:00:00Z");
        using var body = await ReadJson(second);

        second.StatusCode.ShouldBe((HttpStatusCode)422);
        second.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        body.RootElement.GetProperty("code").GetString().ShouldBe("idempotency_key_reused");
        body.RootElement.GetProperty("status").GetInt32().ShouldBe(422);
        factory.Services.GetService(typeof(InMemorySchedulerStore)).ShouldBeOfType<InMemorySchedulerStore>()
            .SnapshotAppointments().Count.ShouldBe(1);
    }

    [Fact]
    public async Task Post_SameInstantWrittenWithAnotherOffset_Replays()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();
        using var first = await Post(client, "k-1", startUtc: "2027-01-12T02:00:00Z");

        using var second = await Post(client, "k-1", startUtc: "2027-01-12T09:00:00+07:00");

        second.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await second.Content.ReadAsStringAsync()).ShouldBe(await first.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Post_TwoCustomersWithTheSameKeyText_BothBook()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var first = await Post(client, "same", Camry, Customer1);
        using var second = await Post(client, "same", Vf8, Customer2);

        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        second.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await second.Content.ReadAsStringAsync()).ShouldNotBe(await first.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Post_AfterA409_RetryWithTheSameKeyBooksOnceTheSlotIsFree()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();
        using var holder = await Post(client, null, Camry, service: BrakeService, startUtc: "2027-01-12T03:00:00Z");
        holder.StatusCode.ShouldBe(HttpStatusCode.Created);
        using var blocked = await Post(client, "k-1", CrV, service: BrakeService, startUtc: "2027-01-12T03:00:00Z");
        blocked.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await client.DeleteAsync(holder.Headers.Location)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        using var retried = await Post(client, "k-1", CrV, service: BrakeService, startUtc: "2027-01-12T03:00:00Z");

        retried.StatusCode.ShouldBe(HttpStatusCode.Created);
    }


    [Fact]
    public async Task Post_After400_TheKeyIsNotConsumed()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();
        using var bad = await Post(client, "k-1", startUtc: "2027-01-12T02:10:00Z");
        bad.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        using var fixedRequest = await Post(client, "k-1");

        fixedRequest.StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Post_KeyOlderThan24Hours_IsTreatedAsNew()
    {
        var clock = new FixedClock(Now);
        using var factory = Factory(clock);
        using var client = factory.CreateClient();
        using var first = await Post(client, "k-1");
        clock.UtcNow = Now.AddHours(25);

        using var second = await Post(client, "k-1", vehicle: CrV);

        second.StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    // An empty value is not tested here: HttpClient does not send an empty header through TestServer. The handler test covers "" and the live curl run covers it end to end.
    [Theory]
    [InlineData("   ")]
    public async Task Post_WhitespaceOnlyKey_Returns400WithAStableCode(string key)
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await Post(client, key);
        using var body = await ReadJson(response);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        body.RootElement.GetProperty("code").GetString().ShouldBe("invalid_idempotency_key");
    }

    [Fact]
    public async Task Post_KeyHeaderSentTwice_Returns400()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/appointments")
        {
            Content = JsonContent.Create(new
            {
                dealershipId = Saigon, customerId = Customer1, vehicleId = Camry, serviceTypeId = OilChange,
                startUtc = "2027-01-12T02:00:00Z",
            }),
        };
        request.Headers.TryAddWithoutValidation("Idempotency-Key", ["a", "b"]);

        using var response = await client.SendAsync(request);
        using var body = await ReadJson(response);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        body.RootElement.GetProperty("code").GetString().ShouldBe("invalid_idempotency_key");
    }

    [Fact]
    public async Task Post_EightIdenticalRequestsInParallel_AllReturn201WithTheSameAppointment()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => Post(client, "parallel"))));
        var bodies = await Task.WhenAll(responses.Select(r => r.Content.ReadAsStringAsync()));

        responses.ShouldAllBe(r => r.StatusCode == HttpStatusCode.Created);
        bodies.Distinct().Count().ShouldBe(1);
        factory.Services.GetService(typeof(InMemorySchedulerStore)).ShouldBeOfType<InMemorySchedulerStore>()
            .SnapshotAppointments().Count.ShouldBe(1);
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    [Fact]
    public async Task Post_WithoutKey_TwoIdenticalRequestsAreNotDeduplicated()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var first = await Post(client, null);
        using var second = await Post(client, null);

        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        second.StatusCode.ShouldBe(HttpStatusCode.Conflict); // same vehicle, same time
    }

    [Fact]
    public async Task Swagger_DocumentsTheIdempotencyKeyHeaderAnd422()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        var swagger = await client.GetStringAsync("/swagger/v1/swagger.json");

        using var document = System.Text.Json.JsonDocument.Parse(swagger);
        var post = document.RootElement.GetProperty("paths").GetProperty("/v1/appointments").GetProperty("post");
        post.GetProperty("parameters").EnumerateArray()
            .Any(p => p.GetProperty("name").GetString() == "Idempotency-Key" && p.GetProperty("in").GetString() == "header")
            .ShouldBeTrue();
        post.GetProperty("responses").TryGetProperty("422", out _).ShouldBeTrue();
    }
}
