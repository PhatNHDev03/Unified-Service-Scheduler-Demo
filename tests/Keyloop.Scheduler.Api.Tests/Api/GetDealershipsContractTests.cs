using System.Net;
using System.Text.Json;
using Keyloop.Scheduler.Api.Tests.Fixtures;
using Keyloop.Scheduler.Domain.Entities;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Api;

public sealed class GetDealershipsContractTests
{
    private static readonly string[] ItemKeys =
        ["id", "name", "address", "timeZone", "openTime", "closeTime", "isActive", "createdAtUtc", "updatedAtUtc"];

    private static readonly DateTimeOffset SeedTime = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task GetDealerships_WithoutQueryParams_Returns200OkWithEnvelopeAll9FieldsAndHidesInternalAuditColumns()
    {
        using var factory = new SchedulerApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/v1/dealerships");
        using var document = await ReadJsonAsync(response);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/json");

        var root = document.RootElement;
        root.ValueKind.ShouldBe(JsonValueKind.Object);
        root.EnumerateObject().Select(p => p.Name).ShouldBe(["items", "nextCursor", "hasMore"], ignoreOrder: true);
        root.GetProperty("nextCursor").ValueKind.ShouldBe(JsonValueKind.Null);
        root.GetProperty("hasMore").ValueKind.ShouldBe(JsonValueKind.False);

        var items = root.GetProperty("items");
        items.ValueKind.ShouldBe(JsonValueKind.Array);
        items.GetArrayLength().ShouldBe(2);

        foreach (var item in items.EnumerateArray())
        {
            item.EnumerateObject().Select(p => p.Name).ShouldBe(ItemKeys, ignoreOrder: true);
            item.TryGetProperty("createdBy", out _).ShouldBeFalse();
            item.TryGetProperty("updatedBy", out _).ShouldBeFalse();
        }

        var saigon = items[0];
        saigon.GetProperty("id").GetString().ShouldBe("11111111-1111-1111-1111-111111111111");
        saigon.GetProperty("name").GetString().ShouldBe("Saigon Central Motors");
        saigon.GetProperty("address").GetString().ShouldBe("123 Le Loi, District 1, Ho Chi Minh City, Vietnam");
        saigon.GetProperty("timeZone").GetString().ShouldBe("Asia/Ho_Chi_Minh");
        saigon.GetProperty("openTime").GetString().ShouldBe("08:00");
        saigon.GetProperty("closeTime").GetString().ShouldBe("17:00");
        saigon.GetProperty("isActive").GetBoolean().ShouldBeTrue();
        saigon.GetProperty("createdAtUtc").GetString().ShouldBe("2026-12-01T00:00:00Z");
        saigon.GetProperty("updatedAtUtc").GetString().ShouldBe("2026-12-01T00:00:00Z");

        var london = items[1];
        london.GetProperty("id").GetString().ShouldBe("11111111-1111-1111-1111-111111111112");
        london.GetProperty("name").GetString().ShouldBe("London West Auto");
        london.GetProperty("address").GetString().ShouldBe("45 Chiswick High Road, London W4 2EF, United Kingdom");
        london.GetProperty("timeZone").GetString().ShouldBe("Europe/London");
        london.GetProperty("openTime").GetString().ShouldBe("08:30");
        london.GetProperty("closeTime").GetString().ShouldBe("17:30");
    }

    [Fact]
    public async Task GetDealerships_WithLimitOneAndCursor_TraversesPagesDeterministicallyWith200Ok()
    {
        using var factory = new SchedulerApiFactory();
        using var client = factory.CreateClient();

        using var page1Response = await client.GetAsync("/v1/dealerships?limit=1");
        using var page1 = await ReadJsonAsync(page1Response);

        page1Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        page1.RootElement.GetProperty("items").GetArrayLength().ShouldBe(1);
        page1.RootElement.GetProperty("items")[0].GetProperty("id").GetString()
            .ShouldBe("11111111-1111-1111-1111-111111111111");
        page1.RootElement.GetProperty("hasMore").GetBoolean().ShouldBeTrue();
        page1.RootElement.GetProperty("nextCursor").GetString().ShouldBe("EREREREREREREREREREREQ");

        using var page2Response = await client.GetAsync("/v1/dealerships?limit=1&cursor=EREREREREREREREREREREQ");
        using var page2 = await ReadJsonAsync(page2Response);

        page2Response.StatusCode.ShouldBe(HttpStatusCode.OK);
        page2.RootElement.GetProperty("items").GetArrayLength().ShouldBe(1);
        page2.RootElement.GetProperty("items")[0].GetProperty("id").GetString()
            .ShouldBe("11111111-1111-1111-1111-111111111112");
        page2.RootElement.GetProperty("hasMore").GetBoolean().ShouldBeFalse();
        page2.RootElement.GetProperty("nextCursor").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task GetDealerships_WithIsActiveFilter_Returns200OkWithMatchingDealershipsOnly()
    {
        using var factory = new SchedulerApiFactory(
        [
            Create("00000000-0000-7000-8000-000000000001", "Active A", isActive: true),
            Create("00000000-0000-7000-8000-000000000002", "Inactive B", isActive: false),
            Create("00000000-0000-7000-8000-000000000003", "Active C", isActive: true),
        ]);
        using var client = factory.CreateClient();

        using var active = await GetJsonAsync(client, "/v1/dealerships?isActive=true");
        using var inactive = await GetJsonAsync(client, "/v1/dealerships?isActive=false");
        using var all = await GetJsonAsync(client, "/v1/dealerships");

        Names(active).ShouldBe(["Active A", "Active C"]);
        Names(inactive).ShouldBe(["Inactive B"]);
        Names(all).Count.ShouldBe(3);
        inactive.RootElement.GetProperty("items")[0].GetProperty("isActive").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task GetDealerships_WhenStoreIsEmpty_Returns200OkWithEmptyEnvelope()
    {
        using var factory = new SchedulerApiFactory(Array.Empty<Dealership>());
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/v1/dealerships");
        using var document = await ReadJsonAsync(response);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        document.RootElement.GetRawText().ShouldBe("""{"items":[],"nextCursor":null,"hasMore":false}""");
    }

    [Fact]
    public async Task OpenApiDocumentAndSwaggerUi_InDevelopment_AreServedAndDescribeDealershipsRoute()
    {
        using var factory = new SchedulerApiFactory();
        using var client = factory.CreateClient();

        using var openApi = await GetJsonAsync(client, "/openapi/v1.json");
        using var swagger = await client.GetAsync("/swagger/index.html");

        openApi.RootElement.GetProperty("paths").TryGetProperty("/v1/dealerships", out var route).ShouldBeTrue();
        route.TryGetProperty("get", out _).ShouldBeTrue();
        swagger.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task SwaggerJson_InDevelopment_IsGeneratedBySwashbuckleAndDescribesDealershipsRoute()
    {
        using var factory = new SchedulerApiFactory();
        using var client = factory.CreateClient();

        using var swaggerJson = await GetJsonAsync(client, "/swagger/v1/swagger.json");

        swaggerJson.RootElement.GetProperty("info").GetProperty("title").GetString().ShouldBe("Keyloop Scheduler");
        swaggerJson.RootElement.GetProperty("info").GetProperty("version").GetString().ShouldBe("v1");
        var get = swaggerJson.RootElement.GetProperty("paths").GetProperty("/v1/dealerships").GetProperty("get");
        get.GetProperty("parameters").EnumerateArray().Select(p => p.GetProperty("name").GetString())
            .ShouldBe(["limit", "cursor", "isActive"], ignoreOrder: true);
        get.GetProperty("responses").TryGetProperty("200", out _).ShouldBeTrue();
    }

    private static Dealership Create(string id, string name, bool isActive) =>
        new(Guid.Parse(id), name, "Address", "Europe/London", new TimeOnly(8, 0), new TimeOnly(17, 0), SeedTime, isActive);

    private static List<string?> Names(JsonDocument document) =>
        document.RootElement.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("name").GetString()).ToList();

    private static async Task<JsonDocument> GetJsonAsync(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await ReadJsonAsync(response);
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync());
}
