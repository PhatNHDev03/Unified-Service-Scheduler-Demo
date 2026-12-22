using System.Text.Json;
using Keyloop.Scheduler.Api.Tests.Fixtures;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Api;

/// <summary>Audit 010-9 and QA-L7: the OpenAPI document describes the error contract the API really implements.</summary>
public sealed class OpenApiErrorContractTests
{
    private static async Task<JsonDocument> Swagger()
    {
        using var factory = new SchedulerApiFactory();
        using var client = factory.CreateClient();
        return JsonDocument.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"));
    }

    private static JsonElement Schema(JsonDocument swagger, string name) =>
        swagger.RootElement.GetProperty("components").GetProperty("schemas").GetProperty(name);

    private static IEnumerable<(string Operation, string Status, JsonElement Response)> Responses(JsonDocument swagger)
    {
        foreach (var path in swagger.RootElement.GetProperty("paths").EnumerateObject())
        {
            foreach (var operation in path.Value.EnumerateObject())
            {
                foreach (var response in operation.Value.GetProperty("responses").EnumerateObject())
                {
                    yield return ($"{operation.Name.ToUpperInvariant()} {path.Name}", response.Name, response.Value);
                }
            }
        }
    }

    [Fact]
    public async Task EveryErrorResponse_IsDeclaredAsApplicationProblemJsonOnly()
    {
        using var swagger = await Swagger();

        var errors = Responses(swagger).Where(r => int.Parse(r.Status) >= 400).ToList();

        errors.Count.ShouldBeGreaterThan(10);
        foreach (var (operation, status, response) in errors)
        {
            response.TryGetProperty("content", out var content).ShouldBeTrue($"{operation} {status} has a body");
            content.EnumerateObject().Select(c => c.Name).ShouldBe(["application/problem+json"], $"{operation} {status}");
        }
    }

    [Fact]
    public async Task ErrorSchemas_DescribeCodeTraceIdErrorsAndSuggestedSlots()
    {
        using var swagger = await Swagger();

        IncludesAll(Names(Schema(swagger, "ProblemResponse")), ["type", "title", "status", "detail", "code", "traceId"]);
        Names(Schema(swagger, "ValidationProblemResponse")).ShouldContain("errors");
        Names(Schema(swagger, "ValidationProblemResponse")).ShouldContain("code");
        Names(Schema(swagger, "SlotConflictProblemResponse")).ShouldContain("suggestedSlots");
        Names(Schema(swagger, "SlotConflictProblemResponse")).ShouldContain("traceId");

        static IEnumerable<string> Names(JsonElement schema) => schema.GetProperty("properties").EnumerateObject().Select(p => p.Name);
    }

    [Fact]
    public async Task BookingOperation_DocumentsEveryStatusItCanReturn()
    {
        using var swagger = await Swagger();

        var post = swagger.RootElement.GetProperty("paths").GetProperty("/v1/appointments").GetProperty("post");

        IncludesAll(post.GetProperty("responses").EnumerateObject().Select(r => r.Name),
            ["201", "400", "404", "409", "413", "415", "422", "500"]);
        post.GetProperty("responses").GetProperty("409").GetProperty("content").GetProperty("application/problem+json")
            .GetProperty("schema").GetProperty("$ref").GetString().ShouldEndWith("SlotConflictProblemResponse");
    }

    [Fact]
    public async Task CreatedResponse_DocumentsTheLocationHeader()
    {
        using var swagger = await Swagger();

        var created = swagger.RootElement.GetProperty("paths").GetProperty("/v1/appointments").GetProperty("post")
            .GetProperty("responses").GetProperty("201");

        created.GetProperty("headers").GetProperty("Location").GetProperty("description").GetString()!.ShouldContain("appointment");
    }

    [Fact]
    public async Task BookingRequestSchema_RequiresEveryPropertyAndDocumentsTheInstantFormat()
    {
        using var swagger = await Swagger();

        var request = Schema(swagger, "BookAppointmentRequest");
        request.GetProperty("required").EnumerateArray().Select(r => r.GetString())
            .ShouldBe(["dealershipId", "customerId", "vehicleId", "serviceTypeId", "startUtc"], ignoreOrder: true);

        var startUtc = request.GetProperty("properties").GetProperty("startUtc");
        startUtc.GetProperty("format").GetString().ShouldBe("date-time");
        startUtc.GetProperty("example").GetString().ShouldBe("2027-01-12T02:00:00Z");
        startUtc.GetProperty("description").GetString()!.ShouldContain("15-minute");
        startUtc.GetProperty("pattern").GetString().ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task EveryEndpoint_DocumentsTheInternalError500()
    {
        using var swagger = await Swagger();

        var withoutIt = Responses(swagger).GroupBy(r => r.Operation).Where(g => g.All(r => r.Status != "500")).Select(g => g.Key);

        withoutIt.ShouldBeEmpty();
    }

    [Fact]
    public async Task EveryEndpoint_DocumentsTheServiceUnavailable503WithRetryAfter()
    {
        using var swagger = await Swagger();

        var operations = Responses(swagger).GroupBy(r => r.Operation).ToList();

        operations.Count.ShouldBeGreaterThan(5);
        foreach (var operation in operations)
        {
            var unavailable = operation.Where(r => r.Status == "503").ToList();
            unavailable.Count.ShouldBe(1, operation.Key);
            unavailable[0].Response.GetProperty("headers").TryGetProperty("Retry-After", out _).ShouldBeTrue(operation.Key);
        }
    }

    private static void IncludesAll(IEnumerable<string> actual, params string[] expected)
    {
        var list = actual.ToList();
        foreach (var name in expected)
        {
            list.ShouldContain(name);
        }
    }
}
