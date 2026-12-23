using System.Net;
using System.Text.Json;
using Keyloop.Scheduler.Api.Tests.Fixtures;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Api;

public sealed class GetCustomerVehiclesContractTests
{
    private const string CustomerWithTwoCars = "22222222-2222-2222-2222-222222222222";
    private const string CustomerWithOneCar = "22222222-2222-2222-2222-222222222223";

    private static readonly string[] ItemKeys = ["id", "vin", "make", "model", "year"];

    [Fact]
    public async Task GetVehicles_ForSeededCustomer_Returns200OkWithOnlyThatCustomersVehiclesAndTheFivePublicFields()
    {
        using var factory = new SchedulerApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/v1/customers/{CustomerWithTwoCars}/vehicles");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/json");
        document.RootElement.EnumerateObject().Select(p => p.Name).ShouldBe(["items"]);

        var items = document.RootElement.GetProperty("items");
        items.GetArrayLength().ShouldBe(2);
        foreach (var item in items.EnumerateArray())
        {
            item.EnumerateObject().Select(p => p.Name).ShouldBe(ItemKeys, ignoreOrder: true);
            item.TryGetProperty("customerId", out _).ShouldBeFalse();
        }

        var camry = items[0];
        camry.GetProperty("id").GetString().ShouldBe("33333333-3333-3333-3333-333333333333");
        camry.GetProperty("vin").GetString().ShouldBe("KLTEST00000000001");
        camry.GetProperty("make").GetString().ShouldBe("Toyota");
        camry.GetProperty("model").GetString().ShouldBe("Camry");
        camry.GetProperty("year").GetInt32().ShouldBe(2021);
        items[1].GetProperty("id").GetString().ShouldBe("33333333-3333-3333-3333-333333333334");
    }

    [Fact]
    public async Task GetVehicles_ForSecondCustomer_DoesNotLeakTheFirstCustomersVehicles()
    {
        using var factory = new SchedulerApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/v1/customers/{CustomerWithOneCar}/vehicles");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var items = document.RootElement.GetProperty("items");
        items.GetArrayLength().ShouldBe(1);
        items[0].GetProperty("id").GetString().ShouldBe("33333333-3333-3333-3333-333333333335");
        items[0].GetProperty("model").GetString().ShouldBe("VF 8");
    }


    [Fact]
    public async Task SwaggerJson_DescribesCustomerVehiclesRoute()
    {
        using var factory = new SchedulerApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/swagger/v1/swagger.json");
        using var swagger = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        var get = swagger.RootElement.GetProperty("paths")
            .GetProperty("/v1/customers/{customerId}/vehicles").GetProperty("get");
        get.GetProperty("parameters").EnumerateArray().Select(p => p.GetProperty("name").GetString())
            .ShouldBe(["customerId"]);
        get.GetProperty("responses").TryGetProperty("200", out _).ShouldBeTrue();
    }
}
