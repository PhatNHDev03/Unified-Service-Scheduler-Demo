using System.Net;
using System.Text.Json;
using Keyloop.Scheduler.Api.Tests.Fixtures;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Infrastructure.Mock;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Api;

/// <summary>HLD §7 and spec 010: the lookup endpoints answer a bad reference with 404 and a bad query with 400, never a silent default.</summary>
public sealed class LookupValidationContractTests
{
    private static async Task<JsonDocument> AssertProblem(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.ShouldBe(status);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        document.RootElement.GetProperty("code").GetString().ShouldBe(code);
        document.RootElement.GetProperty("traceId").GetString().ShouldNotBeNullOrWhiteSpace();
        return document;
    }

    // --- customers/{id}/vehicles ----------------------------------------------------------------------------------------

    [Fact]
    public async Task GetVehicles_UnknownCustomer_Returns404CustomerNotFoundAsProblemDetails()
    {
        using var factory = new SchedulerApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/v1/customers/99999999-9999-9999-9999-999999999999/vehicles");
        using var problem = await AssertProblem(response, HttpStatusCode.NotFound, "customer_not_found");

        problem.RootElement.GetProperty("status").GetInt32().ShouldBe(404);
        problem.RootElement.TryGetProperty("items", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task GetVehicles_ExistingCustomerWithoutVehicles_Returns200EmptyItems()
    {
        var customer = new Customer(Guid.Parse("22222222-2222-2222-2222-222222222299"), "No Car", "n@example.com", "1");
        using var factory = new SchedulerApiFactory(new InMemorySchedulerStore(
            [new Dealership(Guid.NewGuid(), "D", "A", "Europe/London", new TimeOnly(8, 0), new TimeOnly(17, 0), DateTimeOffset.UnixEpoch)],
            customers: [customer]));
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/v1/customers/{customer.Id}/vehicles");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).ShouldBe("""{"items":[]}""");
    }

    // --- dealerships: limit, cursor, repeated parameters ------------------------------------------------------------------

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("101")]
    [InlineData("1000000")]
    public async Task GetDealerships_LimitOutsideOneTo100_Returns400NamingLimitWithoutEchoingIt(string limit)
    {
        using var factory = new SchedulerApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/v1/dealerships?limit={limit}");
        var raw = await response.Content.ReadAsStringAsync();
        using var problem = await AssertProblem(response, HttpStatusCode.BadRequest, "validation_failed");

        problem.RootElement.GetProperty("errors").EnumerateObject().Select(p => p.Name).ShouldBe(["limit"]);
        problem.RootElement.GetProperty("errors").GetProperty("limit")[0].GetString()!.ShouldContain("between 1 and 100");
        raw.ShouldNotContain(limit == "1000000" ? "1000000" : "\"" + limit + "\"");
    }

    [Theory]
    [InlineData("1")]
    [InlineData("100")]
    public async Task GetDealerships_LimitAtTheBoundaries_StillReturns200(string limit)
    {
        using var factory = new SchedulerApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/v1/dealerships?limit={limit}");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("!!!")]
    [InlineData("abc")]
    [InlineData("EREREREREREREREREREREREREREREREREREREREREREQ")]
    [InlineData("a%20b")]
    public async Task GetDealerships_MalformedCursor_Returns400NamingCursorWithoutEchoingIt(string cursor)
    {
        using var factory = new SchedulerApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/v1/dealerships?cursor={cursor}");
        var raw = await response.Content.ReadAsStringAsync();
        using var problem = await AssertProblem(response, HttpStatusCode.BadRequest, "validation_failed");

        problem.RootElement.GetProperty("errors").EnumerateObject().Select(p => p.Name).ShouldBe(["cursor"]);
        problem.RootElement.GetProperty("errors").GetProperty("cursor")[0].GetString()!.ShouldContain("nextCursor");
        raw.ShouldNotContain(cursor);
    }

    [Theory]
    [InlineData("")]
    [InlineData("EREREREREREREREREREREQ")]
    public async Task GetDealerships_AbsentBlankOrValidCursor_Returns200(string cursor)
    {
        using var factory = new SchedulerApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/v1/dealerships?cursor={cursor}");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("/v1/dealerships?limit=1&limit=2", "limit")]
    [InlineData("/v1/dealerships?cursor=EREREREREREREREREREREQ&cursor=EREREREREREREREREREREQ", "cursor")]
    [InlineData("/v1/dealerships?isActive=true&isActive=false", "isActive")]
    public async Task GetDealerships_RepeatedQueryParameter_Returns400(string url, string key)
    {
        using var factory = new SchedulerApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(url);
        using var problem = await AssertProblem(response, HttpStatusCode.BadRequest, "validation_failed");

        problem.RootElement.GetProperty("errors").EnumerateObject().Select(p => p.Name).ShouldBe([key]);
        problem.RootElement.GetProperty("errors").GetProperty(key)[0].GetString().ShouldBe($"{key} must be given only once.");
    }

    [Theory]
    [InlineData("/v1/service-types?x=1&x=2")]
    [InlineData("/v1/customers/22222222-2222-2222-2222-222222222222/vehicles?x=1&x=2")]
    public async Task EndpointsWithoutQueryParameters_IgnoreUnknownRepeatedOnes(string url)
    {
        // Nothing to disambiguate: the rule covers the parameters an endpoint defines (dealerships, availability).
        using var factory = new SchedulerApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(url);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}
