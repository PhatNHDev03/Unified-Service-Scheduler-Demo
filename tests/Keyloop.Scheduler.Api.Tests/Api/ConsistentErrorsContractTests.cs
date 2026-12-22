using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Keyloop.Scheduler.Api.Tests.Fixtures;
using Keyloop.Scheduler.Application.Abstractions.Messaging;
using Keyloop.Scheduler.Application.Appointments;
using Keyloop.Scheduler.Domain.Errors;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Shouldly;
using static Keyloop.Scheduler.Api.Tests.Fixtures.ApiTestHelpers;

namespace Keyloop.Scheduler.Api.Tests.Api;

/// <summary>Spec 010: every error is application/problem+json with a stable code, and leaks nothing internal.</summary>
public sealed partial class ConsistentErrorsContractTests
{
    private const string Dealership = "11111111-1111-1111-1111-111111111111";
    private const string Customer = "22222222-2222-2222-2222-222222222222";
    private const string Vehicle = "33333333-3333-3333-3333-333333333333";
    private const string Service = "44444444-4444-4444-4444-444444444444";

    private static SchedulerApiFactory Factory() => new() { Clock = new FixedClock(Now) };

    private static string Body(string startUtcJson) =>
        $$"""{"dealershipId":"{{Dealership}}","customerId":"{{Customer}}","vehicleId":"{{Vehicle}}","serviceTypeId":"{{Service}}","startUtc":{{startUtcJson}}}""";

    private static Task<HttpResponseMessage> PostRaw(HttpClient client, string content, string mediaType = "application/json") =>
        client.PostAsync("/v1/appointments", new StringContent(content, System.Text.Encoding.UTF8, mediaType));

    [GeneratedRegex(@"^[a-z][A-Za-z0-9]*(\.[a-z][A-Za-z0-9]*)*$")]
    private static partial Regex CamelCasePath();

    [GeneratedRegex(@"\.\s+\S")]
    private static partial Regex SentenceBreak();

    /// <summary>Asserts the common problem shape and returns the parsed body (the caller disposes it).</summary>
    private static async Task<JsonDocument> AssertProblem(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.ShouldBe(status);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        var document = await ReadJson(response);
        var root = document.RootElement;
        root.GetProperty("status").GetInt32().ShouldBe((int)status);
        root.GetProperty("code").GetString().ShouldBe(code);
        root.GetProperty("traceId").GetString().ShouldNotBeNullOrWhiteSpace();
        root.GetProperty("title").GetString().ShouldNotBeNullOrWhiteSpace();
        return document;
    }

    /// <summary>The <c>errors</c> object: camelCase keys, one plain sentence per message, nothing internal, no echo of the input.</summary>
    private static Dictionary<string, string[]> AssertCleanErrors(JsonDocument problem, params string[] echoedInputs)
    {
        var errors = problem.RootElement.GetProperty("errors").EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.EnumerateArray().Select(m => m.GetString()!).ToArray());
        errors.ShouldNotBeEmpty();
        foreach (var (key, messages) in errors)
        {
            CamelCasePath().IsMatch(key).ShouldBeTrue($"error key '{key}' must be camelCase with no '$'");
            messages.ShouldNotBeEmpty();
            messages.Length.ShouldBe(1, $"one message for '{key}', got: {string.Join(" | ", messages)}");
            var message = messages[0];
            message.ShouldNotBeNullOrWhiteSpace();
            SentenceBreak().IsMatch(message).ShouldBeFalse($"'{message}' must be one sentence");
            foreach (var forbidden in new[] { "System.", "Nullable", "Path:", "LineNumber", "BytePositionInLine", "Exception", "Keyloop", "$" })
            {
                message.ShouldNotContain(forbidden);
            }

            foreach (var input in echoedInputs)
            {
                message.ShouldNotContain(input);
            }
        }

        return errors;
    }

    [Theory]
    [InlineData("not json", "body", "not json")]
    [InlineData("", "body", null)]
    [InlineData("null", "body", null)]
    [InlineData("[]", "body", null)]
    public async Task Post_UnreadableBody_Returns400ValidationFailedWithABodyKey(string json, string key, string? echoed)
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await PostRaw(client, json);
        using var problem = await AssertProblem(response, HttpStatusCode.BadRequest, "validation_failed");

        var errors = echoed is null ? AssertCleanErrors(problem) : AssertCleanErrors(problem, echoed);
        errors.Keys.ShouldBe([key]);
    }

    [Fact]
    public async Task Post_TruncatedJson_Returns400WithOnlyCleanMessages()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await PostRaw(client, """{"dealershipId":"11111111-1111-1111-1111-111111111111","cust""");
        using var problem = await AssertProblem(response, HttpStatusCode.BadRequest, "validation_failed");

        AssertCleanErrors(problem).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task Post_EmptyObject_Returns400ListingEveryRequiredFieldInCamelCase()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await PostRaw(client, "{}");
        using var problem = await AssertProblem(response, HttpStatusCode.BadRequest, "validation_failed");

        AssertCleanErrors(problem).Keys.ShouldBe(
            ["dealershipId", "customerId", "vehicleId", "serviceTypeId", "startUtc"], ignoreOrder: true);
    }

    [Theory]
    [InlineData("dealershipId", "\"not-a-guid\"")]
    [InlineData("customerId", "12345")]
    [InlineData("vehicleId", "true")]
    [InlineData("serviceTypeId", "{}")]
    public async Task Post_WrongTypeOrNonGuidId_Returns400NamingOnlyThatField(string field, string valueJson)
    {
        using var factory = Factory();
        using var client = factory.CreateClient();
        var ids = new Dictionary<string, string>
        {
            ["dealershipId"] = $"\"{Dealership}\"",
            ["customerId"] = $"\"{Customer}\"",
            ["vehicleId"] = $"\"{Vehicle}\"",
            ["serviceTypeId"] = $"\"{Service}\"",
        };
        ids[field] = valueJson;
        var json = "{" + string.Join(",", ids.Select(p => $"\"{p.Key}\":{p.Value}")) + ",\"startUtc\":\"2027-01-12T02:00:00Z\"}";

        using var response = await PostRaw(client, json);
        using var problem = await AssertProblem(response, HttpStatusCode.BadRequest, "validation_failed");

        AssertCleanErrors(problem, "not-a-guid").Keys.ShouldBe([field]);
    }

    [Theory]
    [InlineData("1735689600")]                       // numeric
    [InlineData("true")]
    [InlineData("\"yesterday\"")]
    [InlineData("\"2027-01-12T02:00:00\"")]          // no designator
    [InlineData("\"2027-01-12\"")]
    [InlineData("\"2027-01-12T02:00:00+0700\"")]
    public async Task Post_UnacceptableStartUtc_Returns400ValidationFailedOnStartUtc(string startUtcJson)
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await PostRaw(client, Body(startUtcJson));
        using var problem = await AssertProblem(response, HttpStatusCode.BadRequest, "validation_failed");

        AssertCleanErrors(problem, "yesterday", "9999").Keys.ShouldBe(["startUtc"]);
    }

    [Theory]
    [InlineData("0001-01-01T00:00:00Z", "start_in_past")]
    [InlineData("0001-01-01T00:00:00+14:00", "validation_failed")]                 // before year 1 in UTC: not even an instant
    [InlineData("9999-12-31T23:59:59.9999999+14:00", "start_out_of_range")]        // parses (earlier in UTC than the maximum) and is past 2100
    [InlineData("9999-12-31T23:59:59.9999999-14:00", "validation_failed")]         // after year 9999 in UTC: not an instant
    [InlineData("2100-01-01T00:00:00Z", "start_out_of_range")]                     // the bound itself is refused
    public async Task Post_ExtremeInstants_Return400WithExactlyTheDocumentedCode(string startUtc, string code)
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await PostRaw(client, Body($"\"{startUtc}\""));
        using var problem = await AssertProblem(response, HttpStatusCode.BadRequest, code);

        problem.RootElement.GetProperty("code").GetString().ShouldBe(code);
    }

    [Fact]
    public async Task Post_OffsetAndZuluForTheSameInstant_BookTheSameUtcStart()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await PostRaw(client, Body("\"2027-01-12T09:00:00+07:00\""));
        using var body = await ReadJson(response);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        body.RootElement.GetProperty("startUtc").GetString().ShouldBe("2027-01-12T02:00:00Z");
    }

    [Theory]
    [InlineData("/v1/availability", new[] { "dealershipId", "serviceTypeId", "date" }, null)]
    [InlineData("/v1/availability?dealershipId=abc&serviceTypeId=44444444-4444-4444-4444-444444444444&date=2027-01-12", new[] { "dealershipId" }, "abc")]
    [InlineData("/v1/availability?dealershipId=11111111-1111-1111-1111-111111111111&serviceTypeId=nope&date=2027-01-12", new[] { "serviceTypeId" }, "nope")]
    [InlineData("/v1/availability?dealershipId=11111111-1111-1111-1111-111111111111&serviceTypeId=44444444-4444-4444-4444-444444444444&date=12-01-2027", new[] { "date" }, "12-01-2027")]
    [InlineData("/v1/availability?dealershipId=11111111-1111-1111-1111-111111111111&serviceTypeId=44444444-4444-4444-4444-444444444444&date=2027-13-45", new[] { "date" }, "2027-13-45")]
    [InlineData("/v1/availability?dealershipId=11111111-1111-1111-1111-111111111111&dealershipId=11111111-1111-1111-1111-111111111111&serviceTypeId=44444444-4444-4444-4444-444444444444&date=2027-01-12", new[] { "dealershipId" }, null)]
    [InlineData("/v1/availability?dealershipId=11111111-1111-1111-1111-111111111111&serviceTypeId=44444444-4444-4444-4444-444444444444&date=2027-01-12&date=2027-01-13", new[] { "date" }, null)]
    public async Task GetAvailability_BadQuery_Returns400ValidationFailedWithCleanOneSentenceMessages(string url, string[] keys, string? echoed)
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(url);
        using var problem = await AssertProblem(response, HttpStatusCode.BadRequest, "validation_failed");

        var errors = echoed is null ? AssertCleanErrors(problem) : AssertCleanErrors(problem, echoed);
        errors.Keys.ShouldBe(keys, ignoreOrder: true);
    }

    [Fact]
    public async Task GetAvailability_BadDateFormat_NamesTheExpectedFormatWithoutEchoingTheInput()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/v1/availability?dealershipId={Dealership}&serviceTypeId={Service}&date=12-01-2027");
        using var problem = await AssertProblem(response, HttpStatusCode.BadRequest, "validation_failed");

        AssertCleanErrors(problem, "12-01-2027")["date"][0].ShouldContain("YYYY-MM-DD");
    }

    [Theory]
    [InlineData("GET", "/v1/does-not-exist", "not_found", HttpStatusCode.NotFound)]
    [InlineData("GET", "/", "not_found", HttpStatusCode.NotFound)]
    [InlineData("GET", "/v1/appointments/not-a-guid", "not_found", HttpStatusCode.NotFound)]
    [InlineData("DELETE", "/v1/appointments/not-a-guid", "not_found", HttpStatusCode.NotFound)]
    [InlineData("DELETE", "/v1/appointments", "method_not_allowed", HttpStatusCode.MethodNotAllowed)]
    [InlineData("PUT", "/v1/availability", "method_not_allowed", HttpStatusCode.MethodNotAllowed)]
    [InlineData("POST", "/v1/dealerships", "method_not_allowed", HttpStatusCode.MethodNotAllowed)]
    public async Task BodilessFailures_AreProblemDetailsWithAStableCode(string method, string url, string code, HttpStatusCode status)
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), url));
        using var problem = await AssertProblem(response, status, code);

        problem.RootElement.TryGetProperty("errors", out _).ShouldBeFalse();
    }

    [Theory]
    [InlineData("text/plain")]
    [InlineData("application/xml")]
    public async Task Post_UnsupportedMediaType_Returns415ProblemDetails(string mediaType)
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await PostRaw(client, Body("\"2027-01-12T02:00:00Z\""), mediaType);
        using var problem = await AssertProblem(response, HttpStatusCode.UnsupportedMediaType, "unsupported_media_type");

        problem.RootElement.TryGetProperty("errors", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task Post_NoContentType_Returns415ProblemDetails()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/appointments")
        {
            Content = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(Body("\"2027-01-12T02:00:00Z\""))),
        };
        request.Content.Headers.ContentType = null;

        using var response = await client.SendAsync(request);
        using var problem = await AssertProblem(response, HttpStatusCode.UnsupportedMediaType, "unsupported_media_type");
    }

    [Theory]
    [InlineData("/health/live", "Healthy")]
    [InlineData("/health/ready", "Healthy")]
    public async Task HealthEndpoints_KeepTheirPlainTextBodies(string url, string text)
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(url);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("text/plain");
        (await response.Content.ReadAsStringAsync()).ShouldBe(text);
    }

    [Fact]
    public async Task BusinessError_StillCarriesItsOwnCodeAndExtensions()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();
        (await PostBooking(client, Saigon, Customer1, Camry, OilChange, Utc(2))).Dispose();
        (await PostBooking(client, Saigon, Customer1, CrV, OilChange, Utc(2))).Dispose();

        using var response = await PostBooking(client, Saigon, Customer2, Vf8, OilChange, Utc(2));
        using var problem = await AssertProblem(response, HttpStatusCode.Conflict, "no_resources_available");

        problem.RootElement.GetProperty("suggestedSlots").GetArrayLength().ShouldBeGreaterThan(0);
    }

    // --- 500 -----------------------------------------------------------------------------------------------------

    private const string Secret = "secret-connection-detail";

    private sealed class ThrowingGetAppointmentHandler : IQueryHandler<GetAppointmentQuery, AppointmentDto>
    {
        public Task<Result<AppointmentDto>> HandleAsync(GetAppointmentQuery query, CancellationToken ct = default) =>
            throw new InvalidOperationException(Secret);
    }

    private static SchedulerApiFactory FailingFactory(CapturingLoggerProvider logs, string? environment = null) => new()
    {
        Clock = new FixedClock(Now),
        Environment = environment,
        ConfigureLogging = logging => logging.AddProvider(logs),
        ConfigureTestServices = services =>
        {
            services.RemoveAll<IQueryHandler<GetAppointmentQuery, AppointmentDto>>();
            services.AddScoped<IQueryHandler<GetAppointmentQuery, AppointmentDto>, ThrowingGetAppointmentHandler>();
        },
    };

    [Theory]
    [InlineData("Production")]
    [InlineData("Development")]
    public async Task UnexpectedException_Returns500GenericProblemDetailsAndIsLoggedAtError(string environment)
    {
        var logs = new CapturingLoggerProvider();
        using var factory = FailingFactory(logs, environment);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/v1/appointments/{Guid.NewGuid()}");
        var raw = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        using var problem = JsonDocument.Parse(raw);
        problem.RootElement.GetProperty("code").GetString().ShouldBe("internal_error");
        problem.RootElement.GetProperty("status").GetInt32().ShouldBe(500);
        problem.RootElement.GetProperty("traceId").GetString().ShouldNotBeNullOrWhiteSpace();
        raw.ShouldNotContain(Secret);
        raw.ShouldNotContain("InvalidOperationException");
        raw.ShouldNotContain("Exception");
        raw.ShouldNotContain("   at ");
        raw.ShouldNotContain(".cs");

        // Exactly one Error entry, and it is ours (event 1900) carrying the very trace id the client was given.
        var errors = logs.Entries.Where(e => e.Level >= LogLevel.Error).ToList();
        var entry = errors.ShouldHaveSingleItem();
        entry.EventId.Id.ShouldBe(1900);
        entry.EventId.Name.ShouldBe("UnhandledException");
        entry.Values["TraceId"].ShouldBe(problem.RootElement.GetProperty("traceId").GetString());
        entry.Values["Path"].ShouldBeOfType<string>().ShouldStartWith("/v1/appointments/");
    }

    [Fact]
    public async Task UnexpectedException_ThenNextRequest_ServerKeepsServing()
    {
        var logs = new CapturingLoggerProvider();
        using var factory = FailingFactory(logs);
        using var client = factory.CreateClient();
        (await client.GetAsync($"/v1/appointments/{Guid.NewGuid()}")).Dispose();

        using var response = await client.GetAsync("/v1/service-types");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}
