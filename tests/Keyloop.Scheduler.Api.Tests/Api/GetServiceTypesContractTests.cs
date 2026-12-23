using System.Net;
using System.Text.Json;
using Keyloop.Scheduler.Api.Tests.Fixtures;
using Keyloop.Scheduler.Infrastructure.Mock;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Api;

public sealed class GetServiceTypesContractTests
{
    private static readonly string[] ItemKeys = ["id", "name", "durationMinutes", "requiredBayType"];

    [Fact]
    public async Task GetServiceTypes_Returns200OkWithItemsOnlyEnvelopeAndExactlyTheFourPublicFields()
    {
        using var factory = new SchedulerApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/v1/service-types");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/json");

        var root = document.RootElement;
        root.EnumerateObject().Select(p => p.Name).ShouldBe(["items"]);

        var items = root.GetProperty("items");
        items.GetArrayLength().ShouldBe(4);
        foreach (var item in items.EnumerateArray())
        {
            item.EnumerateObject().Select(p => p.Name).ShouldBe(ItemKeys, ignoreOrder: true);
        }

        items.EnumerateArray().Select(i => i.GetProperty("id").GetString()).ShouldBe(
        [
            "44444444-4444-4444-4444-444444444444",
            "44444444-4444-4444-4444-444444444445",
            "44444444-4444-4444-4444-444444444446",
            "44444444-4444-4444-4444-444444444447",
        ]);

        var brake = items[1];
        brake.GetProperty("name").GetString().ShouldBe("Brake Service");
        brake.GetProperty("durationMinutes").GetInt32().ShouldBe(90);
        brake.GetProperty("requiredBayType").GetString().ShouldBe("Lift");
    }

    [Fact]
    public async Task GetServiceTypes_WithEmptyCatalog_Returns200OkWithEmptyItemsArray()
    {
        using var factory = new SchedulerApiFactory(new InMemorySchedulerStore([]));
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/v1/service-types");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        document.RootElement.GetProperty("items").ValueKind.ShouldBe(JsonValueKind.Array);
        document.RootElement.GetProperty("items").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task SwaggerJson_DescribesServiceTypesRoute()
    {
        using var factory = new SchedulerApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/swagger/v1/swagger.json");
        using var swagger = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        var get = swagger.RootElement.GetProperty("paths").GetProperty("/v1/service-types").GetProperty("get");
        get.GetProperty("responses").TryGetProperty("200", out _).ShouldBeTrue();
    }
}
