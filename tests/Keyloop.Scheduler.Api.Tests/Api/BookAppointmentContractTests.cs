using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Keyloop.Scheduler.Api.Tests.Fixtures;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Infrastructure.Mock;
using Shouldly;
using static Keyloop.Scheduler.Api.Tests.Fixtures.ApiTestHelpers;

namespace Keyloop.Scheduler.Api.Tests.Api;

public sealed class BookAppointmentContractTests
{
    private static readonly string[] AppointmentKeys =
    [
        "id", "dealershipId", "customerId", "vehicleId", "serviceTypeId", "technicianId", "serviceBayId",
        "startUtc", "endUtc", "status", "createdAtUtc",
    ];

    private static SchedulerApiFactory Factory(InMemorySchedulerStore? store = null) =>
        store is null
            ? new SchedulerApiFactory { Clock = new FixedClock(Now) }
            : new SchedulerApiFactory(store) { Clock = new FixedClock(Now) };

    [Fact]
    public async Task Post_ValidRequest_Returns201WithLocationAndTheDocumentedBody()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await PostBooking(client, Saigon, Customer1, Camry, OilChange, Utc(2));
        using var body = await ReadJson(response);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/json");
        var root = body.RootElement;
        root.EnumerateObject().Select(p => p.Name).ShouldBe(AppointmentKeys, ignoreOrder: true);
        var id = root.GetProperty("id").GetGuid();
        response.Headers.Location!.ToString().ShouldBe($"/v1/appointments/{id}");
        root.GetProperty("dealershipId").GetGuid().ShouldBe(Saigon);
        root.GetProperty("customerId").GetGuid().ShouldBe(Customer1);
        root.GetProperty("vehicleId").GetGuid().ShouldBe(Camry);
        root.GetProperty("serviceTypeId").GetGuid().ShouldBe(OilChange);
        root.GetProperty("startUtc").GetString().ShouldBe("2027-01-12T02:00:00Z");
        root.GetProperty("endUtc").GetString().ShouldBe("2027-01-12T02:30:00Z");
        root.GetProperty("status").GetString().ShouldBe("Confirmed");
        root.GetProperty("createdAtUtc").GetString().ShouldBe("2027-01-01T00:00:00Z");
        root.GetProperty("technicianId").GetGuid().ShouldBe(Guid.Parse("66666666-6666-6666-6666-666666666667")); // the General-only technician (spec 011)
        root.GetProperty("serviceBayId").GetGuid().ShouldBe(Guid.Parse("77777777-7777-7777-7777-777777777701"));
    }

    [Fact]
    public async Task Get_AfterBooking_ReturnsTheSameAppointment()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();
        using var created = await PostBooking(client, Saigon, Customer1, Camry, OilChange, Utc(2));
        var location = created.Headers.Location!;

        using var response = await client.GetAsync(location);
        using var fetched = await ReadJson(response);
        using var original = await ReadJson(created);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        fetched.RootElement.GetRawText().ShouldBe(original.RootElement.GetRawText());
    }

    [Fact]
    public async Task Get_UnknownAppointment_Returns404ProblemDetails()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/v1/appointments/{Guid.NewGuid()}");
        using var body = await ReadJson(response);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        body.RootElement.GetProperty("code").GetString().ShouldBe("appointment_not_found");
    }

    [Theory]
    [InlineData(2026, 12, 31, 2, 0, "start_in_past")]
    [InlineData(2027, 1, 12, 2, 10, "start_off_grid")]
    [InlineData(9999, 12, 31, 2, 0, "start_out_of_range")]
    [InlineData(2027, 1, 12, 0, 45, "outside_opening_hours")]
    [InlineData(2027, 1, 12, 10, 0, "outside_opening_hours")]
    public async Task Post_BreakingABookingRule_Returns400WithAStableCode(int year, int month, int day, int hour, int minute, string code)
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await PostBooking(
            client, Saigon, Customer1, Camry, OilChange, new DateTimeOffset(year, month, day, hour, minute, 0, TimeSpan.Zero));
        using var body = await ReadJson(response);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        body.RootElement.GetProperty("code").GetString().ShouldBe(code);
        body.RootElement.GetProperty("status").GetInt32().ShouldBe(400);
    }

    [Fact]
    public async Task Post_VehicleOfAnotherCustomer_Returns400()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await PostBooking(client, Saigon, Customer1, Vf8, OilChange, Utc(2));
        using var body = await ReadJson(response);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        body.RootElement.GetProperty("code").GetString().ShouldBe("vehicle_not_owned");
    }

    [Theory]
    [InlineData("dealership", "dealership_not_found")]
    [InlineData("customer", "customer_not_found")]
    [InlineData("vehicle", "vehicle_not_found")]
    [InlineData("serviceType", "service_type_not_found")]
    public async Task Post_UnknownReference_Returns404(string unknown, string code)
    {
        using var factory = Factory();
        using var client = factory.CreateClient();
        var unknownId = Guid.NewGuid();

        using var response = await PostBooking(
            client,
            unknown == "dealership" ? unknownId : Saigon,
            unknown == "customer" ? unknownId : Customer1,
            unknown == "vehicle" ? unknownId : Camry,
            unknown == "serviceType" ? unknownId : OilChange,
            Utc(2));
        using var body = await ReadJson(response);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        body.RootElement.GetProperty("code").GetString().ShouldBe(code);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"dealershipId":"11111111-1111-1111-1111-111111111111"}""")]
    [InlineData("""{"dealershipId":"not-a-guid","customerId":"22222222-2222-2222-2222-222222222222","vehicleId":"33333333-3333-3333-3333-333333333333","serviceTypeId":"44444444-4444-4444-4444-444444444444","startUtc":"2027-01-12T02:00:00Z"}""")]
    [InlineData("""{"dealershipId":"11111111-1111-1111-1111-111111111111","customerId":"22222222-2222-2222-2222-222222222222","vehicleId":"33333333-3333-3333-3333-333333333333","serviceTypeId":"44444444-4444-4444-4444-444444444444","startUtc":"yesterday"}""")]
    [InlineData("""{"dealershipId":"11111111-1111-1111-1111-111111111111","customerId":"22222222-2222-2222-2222-222222222222","vehicleId":"33333333-3333-3333-3333-333333333333","serviceTypeId":"44444444-4444-4444-4444-444444444444","startUtc":"2027-01-12T02:00:00"}""")]
    [InlineData("not json")]
    public async Task Post_MalformedBody_Returns400(string json)
    {
        using var factory = Factory();
        using var client = factory.CreateClient();
        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");

        using var response = await client.PostAsync("/v1/appointments", content);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Post_AllBaysTaken_Returns409WithNearestSuggestedSlots()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();
        (await PostBooking(client, Saigon, Customer1, Camry, OilChange, Utc(2))).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await PostBooking(client, Saigon, Customer1, CrV, OilChange, Utc(2))).StatusCode.ShouldBe(HttpStatusCode.Created);

        using var response = await PostBooking(client, Saigon, Customer2, Vf8, OilChange, Utc(2)); // Saigon has 2 General bays
        using var body = await ReadJson(response);

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        body.RootElement.GetProperty("code").GetString().ShouldBe("no_resources_available");
        var suggestions = body.RootElement.GetProperty("suggestedSlots");
        suggestions.GetArrayLength().ShouldBe(3);
        suggestions.EnumerateArray().Select(s => s.GetProperty("startUtc").GetString())
            .ShouldBe(["2027-01-12T01:30:00Z", "2027-01-12T02:30:00Z", "2027-01-12T01:15:00Z"]);
        suggestions[0].EnumerateObject().Select(p => p.Name).ShouldBe(["startUtc", "endUtc"], ignoreOrder: true);
    }

    [Fact]
    public async Task Post_SameVehicleTwiceAtOverlappingTimes_Returns409WithoutSuggestions()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();
        (await PostBooking(client, Saigon, Customer1, Camry, OilChange, Utc(2))).StatusCode.ShouldBe(HttpStatusCode.Created);

        using var response = await PostBooking(client, Saigon, Customer1, Camry, BrakeService, Utc(2, 15));
        using var body = await ReadJson(response);

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        body.RootElement.GetProperty("code").GetString().ShouldBe("vehicle_already_booked");
        body.RootElement.TryGetProperty("suggestedSlots", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task Post_SameVehicleBackToBack_IsAccepted()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();
        (await PostBooking(client, Saigon, Customer1, Camry, OilChange, Utc(2))).StatusCode.ShouldBe(HttpStatusCode.Created);

        using var response = await PostBooking(client, Saigon, Customer1, Camry, OilChange, Utc(2, 30));

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Post_SixteenParallelRequestsForTheOnlyTechnicianAndBay_ExactlyOneSucceeds()
    {
        var vehicles = Enumerable.Range(1, 16)
            .Select(i => new Vehicle(Guid.NewGuid(), Customer1, $"KLPARALLEL{i:D7}", "Make", "Model", 2020))
            .ToList();
        var skill = Guid.Parse("55555555-5555-5555-5555-555555555555");
        var store = new InMemorySchedulerStore(
            MockSeedData.CreateDealerships(),
            MockSeedData.CreateServiceTypes(),
            vehicles,
            [new Technician(Guid.NewGuid(), Saigon, "Only", [skill])],
            [new ServiceBay(Guid.NewGuid(), Saigon, "Only bay", BayType.General)],
            customers: MockSeedData.CreateCustomers());
        using var factory = Factory(store);
        using var client = factory.CreateClient();

        var responses = await Task.WhenAll(vehicles.Select(v =>
            Task.Run(() => PostBooking(client, Saigon, Customer1, v.Id, OilChange, Utc(2)))));

        responses.Count(r => r.StatusCode == HttpStatusCode.Created).ShouldBe(1);
        responses.Count(r => r.StatusCode == HttpStatusCode.Conflict).ShouldBe(15);
        store.SnapshotAppointments().Count.ShouldBe(1);
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    [Fact]
    public async Task Post_SixteenParallelRequestsWithTwoBays_ExactlyTwoSucceedOnDifferentTechniciansAndBays()
    {
        var vehicles = Enumerable.Range(1, 16)
            .Select(i => new Vehicle(Guid.NewGuid(), Customer1, $"KLPARALLEL{i:D7}", "Make", "Model", 2020))
            .ToList();
        var store = new InMemorySchedulerStore(
            MockSeedData.CreateDealerships(),
            MockSeedData.CreateServiceTypes(),
            vehicles,
            MockSeedData.CreateTechnicians(),
            MockSeedData.CreateServiceBays(),
            customers: MockSeedData.CreateCustomers());
        using var factory = Factory(store);
        using var client = factory.CreateClient();

        var responses = await Task.WhenAll(vehicles.Select(v =>
            Task.Run(() => PostBooking(client, Saigon, Customer1, v.Id, OilChange, Utc(2)))));

        responses.Count(r => r.StatusCode == HttpStatusCode.Created).ShouldBe(2);
        responses.Count(r => r.StatusCode == HttpStatusCode.Conflict).ShouldBe(14);
        var stored = store.SnapshotAppointments();
        stored.Select(a => a.TechnicianId).Distinct().Count().ShouldBe(2);
        stored.Select(a => a.ServiceBayId).Distinct().Count().ShouldBe(2);
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    [Fact]
    public async Task SwaggerJson_DescribesAppointmentRoutes()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/swagger/v1/swagger.json");
        using var swagger = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        var paths = swagger.RootElement.GetProperty("paths");
        var post = paths.GetProperty("/v1/appointments").GetProperty("post").GetProperty("responses");
        foreach (var status in new[] { "201", "400", "404", "409" })
        {
            post.TryGetProperty(status, out _).ShouldBeTrue(status);
        }

        paths.GetProperty("/v1/appointments/{id}").GetProperty("get").GetProperty("responses")
            .TryGetProperty("404", out _).ShouldBeTrue();
    }
}
