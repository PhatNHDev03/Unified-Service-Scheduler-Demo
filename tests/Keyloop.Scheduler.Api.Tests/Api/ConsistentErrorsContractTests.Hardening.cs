using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Keyloop.Scheduler.Api.Tests.Fixtures;
using Keyloop.Scheduler.Application.Abstractions.Messaging;
using Keyloop.Scheduler.Application.Appointments;
using Keyloop.Scheduler.Domain.Errors;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Shouldly;
using static Keyloop.Scheduler.Api.Tests.Fixtures.ApiTestHelpers;

namespace Keyloop.Scheduler.Api.Tests.Api;

/// <summary>Spec 010 hardening (audit 010-1, 010-2, 010-4, 010-6, QA-M1, QA-M2, QA-L1, QA-L2): client faults are never a 500.</summary>
public sealed partial class ConsistentErrorsContractTests
{
    private static string[] ErrorEvents(CapturingLoggerProvider logs) =>
        logs.Entries.Where(e => e.Level >= LogLevel.Error).Select(e => $"{e.Category}: {e.Message}").ToArray();

    // --- exceptions thrown inside the pipeline by the client's own fault ------------------------------------------

    private sealed class ConfigurableThrowingGetAppointmentHandler(Func<CancellationToken, Task> body) : IQueryHandler<GetAppointmentQuery, AppointmentDto>
    {
        public async Task<Result<AppointmentDto>> HandleAsync(GetAppointmentQuery query, CancellationToken ct = default)
        {
            await body(ct);
            throw new InvalidOperationException("the body above should not return");
        }
    }

    private static SchedulerApiFactory ThrowingFactory(CapturingLoggerProvider logs, Func<CancellationToken, Task> body, Action<IServiceCollection>? more = null) => new()
    {
        Clock = new FixedClock(Now),
        ConfigureLogging = logging => logging.AddProvider(logs),
        ConfigureTestServices = services =>
        {
            services.RemoveAll<IQueryHandler<GetAppointmentQuery, AppointmentDto>>();
            services.AddScoped<IQueryHandler<GetAppointmentQuery, AppointmentDto>>(_ => new ConfigurableThrowingGetAppointmentHandler(body));
            more?.Invoke(services);
        },
    };

    [Theory]
    [InlineData(413, "payload_too_large")]
    [InlineData(408, "request_timeout")]
    [InlineData(400, "bad_request")]
    public async Task ClientFaultInsideThePipeline_BadHttpRequestException_KeepsItsOwnStatusAndIsNotLoggedAsError(int status, string code)
    {
        var logs = new CapturingLoggerProvider();
        using var factory = ThrowingFactory(logs, _ => throw new BadHttpRequestException(Secret, status));
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/v1/appointments/{Guid.NewGuid()}");
        var raw = await response.Content.ReadAsStringAsync();
        using var problem = JsonDocument.Parse(raw);

        ((int)response.StatusCode).ShouldBe(status);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        problem.RootElement.GetProperty("code").GetString().ShouldBe(code);
        problem.RootElement.GetProperty("status").GetInt32().ShouldBe(status);
        problem.RootElement.GetProperty("traceId").GetString().ShouldNotBeNullOrWhiteSpace();
        raw.ShouldNotContain(Secret);
        ErrorEvents(logs).ShouldBeEmpty();
        var entry = logs.Entries.Where(e => e.EventId.Name == "ClientRequestRejected").ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Information);
    }

    [Fact]
    public async Task ClientAbortsTheRequest_NothingIsLoggedAsErrorAndNoUnhandledExceptionEvent()
    {
        var logs = new CapturingLoggerProvider();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var factory = ThrowingFactory(logs, async ct =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
        });
        using var client = factory.CreateClient();
        using var cts = new CancellationTokenSource();

        var call = client.GetAsync($"/v1/appointments/{Guid.NewGuid()}", cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await cts.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(call);

        // The server finishes the aborted request on its own thread: wait until the hosting layer says so.
        await WaitUntilAsync(() => logs.Entries.Any(e => e.Message.StartsWith("Request finished", StringComparison.Ordinal)));
        ErrorEvents(logs).ShouldBeEmpty();
        logs.Entries.ShouldNotContain(e => e.EventId.Name == "UnhandledException");
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            (DateTime.UtcNow < deadline).ShouldBeTrue("condition was not reached in 10 s");
            await Task.Delay(20);
        }
    }

    // --- body unreadable because of the charset ---------------------------------------------------------------------

    [Theory]
    [InlineData("application/json; charset=utf-16", new byte[] { 0x7B, 0x22, 0xD8, 0xA0, 0x7D })]  // odd offset: 0xD8 pairs into a lone high surrogate
    [InlineData("application/json; charset=utf-16", new byte[] { 0x00, 0xD8, 0x00, 0xD8 })]        // two high surrogates in a row
    public async Task Post_BodyThatIsInvalidInItsDeclaredCharset_Returns400ValidationFailedNever500(string contentType, byte[] body)
    {
        var logs = new CapturingLoggerProvider();
        using var factory = new SchedulerApiFactory { Clock = new FixedClock(Now), ConfigureLogging = l => l.AddProvider(logs) };
        using var client = factory.CreateClient();
        using var content = new ByteArrayContent(body);
        content.Headers.TryAddWithoutValidation("Content-Type", contentType);

        using var response = await client.PostAsync("/v1/appointments", content);
        using var problem = await AssertProblem(response, HttpStatusCode.BadRequest, "validation_failed");

        AssertCleanErrors(problem).Keys.ShouldBe(["body"]);
        ErrorEvents(logs).ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_InvalidUtf8Bytes_Returns400ValidationFailedNever500()
    {
        var logs = new CapturingLoggerProvider();
        using var factory = new SchedulerApiFactory { Clock = new FixedClock(Now), ConfigureLogging = l => l.AddProvider(logs) };
        using var client = factory.CreateClient();
        using var content = new ByteArrayContent([0x7B, 0x22, 0xFF, 0xFE, 0x22, 0x3A, 0x7D]);
        content.Headers.TryAddWithoutValidation("Content-Type", "application/json");

        using var response = await client.PostAsync("/v1/appointments", content);
        using var problem = await AssertProblem(response, HttpStatusCode.BadRequest, "validation_failed");

        AssertCleanErrors(problem).Keys.ShouldBe(["body"]);
        ErrorEvents(logs).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("application/json; charset=foo")]
    [InlineData("application/json; charset=utf-32")]
    public async Task Post_UnknownCharset_StaysAt415(string contentType)
    {
        using var factory = Factory();
        using var client = factory.CreateClient();
        using var content = new ByteArrayContent(Encoding.UTF8.GetBytes("{}"));
        content.Headers.TryAddWithoutValidation("Content-Type", contentType);

        using var response = await client.PostAsync("/v1/appointments", content);

        (await AssertProblem(response, HttpStatusCode.UnsupportedMediaType, "unsupported_media_type")).Dispose();
    }

    // --- request body size (real Kestrel: TestServer has no body limit) --------------------------------------------------

    private static SchedulerApiFactory KestrelFactory(CapturingLoggerProvider logs)
    {
        var factory = new SchedulerApiFactory { Clock = new FixedClock(Now), ConfigureLogging = l => l.AddProvider(logs) };
        factory.UseKestrel(0);
        factory.StartServer();
        return factory;
    }


    /// <summary>
    /// "Expect: 100-continue": the client waits for the server's verdict before it streams megabytes. Without it a server that
    /// answers 413 and closes the connection can reset the client's upload before the answer is read.
    /// </summary>
    private static async Task<HttpResponseMessage> PostExpectingARefusal(HttpClient client, HttpContent content)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/appointments") { Content = content };
        request.Headers.ExpectContinue = true;
        return await client.SendAsync(request);
    }
    [Fact]
    public async Task Post_FiveMegabyteBodyWithContentLength_Returns413ProblemDetailsNever500()
    {
        var logs = new CapturingLoggerProvider();
        using var factory = KestrelFactory(logs);
        using var client = factory.CreateClient();
        var junk = "{\"junk\":\"" + new string('x', 5 * 1024 * 1024) + "\"}";

        using var response = await PostExpectingARefusal(client, new StringContent(junk, Encoding.UTF8, "application/json"));
        using var problem = await AssertProblem(response, HttpStatusCode.RequestEntityTooLarge, "payload_too_large");

        problem.RootElement.TryGetProperty("errors", out _).ShouldBeFalse();
        (await response.Content.ReadAsStringAsync()).Length.ShouldBeLessThan(2_000);
        ErrorEvents(logs).ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_ChunkedBodyOverTheLimit_Returns413ProblemDetailsNever500()
    {
        var logs = new CapturingLoggerProvider();
        using var factory = KestrelFactory(logs);
        using var client = factory.CreateClient();
        using var content = new StreamContent(new RepeatingStream(5 * 1024 * 1024));
        content.Headers.TryAddWithoutValidation("Content-Type", "application/json");

        using var response = await PostExpectingARefusal(client, content);

        (await AssertProblem(response, HttpStatusCode.RequestEntityTooLarge, "payload_too_large")).Dispose();
        ErrorEvents(logs).ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_BodyJustUnderTheLimit_IsStillProcessed()
    {
        var logs = new CapturingLoggerProvider();
        using var factory = KestrelFactory(logs);
        using var client = factory.CreateClient();
        var padding = new string('x', 60 * 1024);

        using var response = await PostRaw(client, Body("\"2027-01-12T02:00:00Z\"").TrimEnd('}') + $",\"note\":\"{padding}\"}}");

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Post_ClientHangsUpBeforeSendingTheWholeBody_IsNotLoggedAsAnError()
    {
        // A response cannot be delivered to a client that has gone, so this case cannot be asserted as a status code;
        // what matters is that the server does not report the client's early hang-up as its own failure.
        var logs = new CapturingLoggerProvider();
        using var factory = KestrelFactory(logs);
        using var client = factory.CreateClient();

        using (var tcp = new TcpClient())
        {
            await tcp.ConnectAsync(IPAddress.Loopback, client.BaseAddress!.Port);
            var request = "POST /v1/appointments HTTP/1.1\r\nHost: localhost\r\nContent-Type: application/json\r\nContent-Length: 500\r\n\r\n{\"dealershipId\":";
            await tcp.GetStream().WriteAsync(Encoding.ASCII.GetBytes(request));
            await tcp.GetStream().FlushAsync();
            await Task.Delay(100); // let the server start reading the body
        } // disposing closes the socket with 16 of 500 promised bytes sent

        await WaitUntilAsync(() => logs.Entries.Any(e =>
            e.EventId.Name is "UnhandledException" or "ClientRequestRejected"
            || e.Message.StartsWith("Request finished", StringComparison.Ordinal)));
        ErrorEvents(logs).ShouldBeEmpty();
    }

    private sealed class RepeatingStream(long length) : Stream
    {
        private long _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _position; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var n = (int)Math.Min(buffer.Length, length - _position);
            buffer[..n].Fill((byte)'x');
            _position += n;
            return n;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    // --- the 500 handler's own failure (010-6) ---------------------------------------------------------------------------

    /// <summary>Makes every write to the response fail, as when the client has gone away in the middle of the error answer.</summary>
    private sealed class FailingResponseBodyFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                context.Response.Body = new FailingWriteStream(context.Response.Body);
                await nextMiddleware();
            });
            next(app);
        };
    }

    private sealed class FailingWriteStream(Stream inner) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new IOException("simulated write failure SECRET-WRITE");
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => throw new IOException("simulated write failure SECRET-WRITE");
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => throw new IOException("simulated write failure SECRET-WRITE");
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Development")]
    public async Task UnexpectedException_WhenWritingTheErrorBodyFails_ReturnsPlain500WithoutTheDeveloperExceptionPage(string environment)
    {
        var logs = new CapturingLoggerProvider();
        using var factory = new SchedulerApiFactory
        {
            Clock = new FixedClock(Now),
            Environment = environment,
            ConfigureLogging = logging => logging.AddProvider(logs),
            ConfigureTestServices = services =>
            {
                services.RemoveAll<IQueryHandler<GetAppointmentQuery, AppointmentDto>>();
                services.AddScoped<IQueryHandler<GetAppointmentQuery, AppointmentDto>, ThrowingGetAppointmentHandler>();
                services.AddSingleton<IStartupFilter, FailingResponseBodyFilter>();
            },
        };
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/v1/appointments/{Guid.NewGuid()}");
        var raw = await response.Content.ReadAsStringAsync();

        response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        raw.ShouldNotContain(Secret);
        raw.ShouldNotContain("SECRET-WRITE");
        raw.ShouldNotContain("   at ");
        logs.Entries.ShouldContain(e => e.EventId.Name == "UnhandledException");
        logs.Entries.ShouldContain(e => e.EventId.Name == "ErrorResponseNotWritten" && e.Level == LogLevel.Error);
        logs.Entries.ShouldNotContain(e => e.Category.StartsWith("Microsoft.AspNetCore.Diagnostics", StringComparison.Ordinal) && e.Level >= LogLevel.Error);
    }

    // --- errors keys and messages never echo client text (010-4, QA-L2) ---------------------------------------------------

    [Theory]
    [InlineData("""{"x":{"y":[1,}""", "x")]
    [InlineData("""{"a@b.com 0912345678":}""", "a@b.com")]
    [InlineData("""{"user@example.com":{"deep":}}""", "user@example.com")]
    [InlineData("""{"a":}""", null)]
    [InlineData("""{"startUtc":""", null)]
    [InlineData("""{"dealershipId":"11111111-1111-1111-1111-111111111111","startUtc":""", null)]
    public async Task Post_MalformedJsonAtAnyPath_ReportsTheBodyNotAFieldAndEchoesNothing(string json, string? echoed)
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await PostRaw(client, json);
        var raw = await response.Content.ReadAsStringAsync();
        using var problem = JsonDocument.Parse(raw);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        problem.RootElement.GetProperty("code").GetString().ShouldBe("validation_failed");
        AssertCleanErrors(problem).Keys.ShouldBe(["body"]);
        if (echoed is not null)
        {
            raw.ShouldNotContain(echoed);
        }
    }

    [Fact]
    public async Task Post_MalformedJsonWithAHalfMegabyteKey_KeepsTheAnswerSmall()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();
        var key = new string('k', 500_000);

        using var response = await PostRaw(client, "{\"" + key + "\":}");
        var raw = await response.Content.ReadAsStringAsync();

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        raw.Length.ShouldBeLessThan(2_000);
    }

    [Fact]
    public async Task Post_TypeErrorOnARealField_StillNamesThatField()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await PostRaw(client, """{"dealershipId":5}""");
        using var problem = await AssertProblem(response, HttpStatusCode.BadRequest, "validation_failed");

        AssertCleanErrors(problem).Keys.ShouldContain("dealershipId");
        
    }

    // --- date hint (010-2) -------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("a")]
    [InlineData("-")]
    [InlineData("e")]
    [InlineData("d")]
    [InlineData("Y")]
    [InlineData("YYYY-MM-DD")]
    [InlineData("MM")]
    [InlineData("")]
    [InlineData("2027-1-2")]
    public async Task GetAvailability_AnyBadDate_AlwaysNamesTheExpectedFormat(string date)
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/v1/availability?dealershipId={Dealership}&serviceTypeId={Service}&date={Uri.EscapeDataString(date)}");
        using var problem = await AssertProblem(response, HttpStatusCode.BadRequest, "validation_failed");

        var errors = AssertCleanErrors(problem);
        errors.Keys.ShouldBe(["date"]);
        errors["date"][0].ShouldContain("YYYY-MM-DD");
    }

    // --- problem+json everywhere (QA-L1) --------------------------------------------------------------------------------------

    public static TheoryData<string, string, string?> ValidationEndpoints => new()
    {
        { "GET", "/v1/dealerships?limit=abc", null },
        { "GET", "/v1/dealerships?isActive=maybe", null },
        { "GET", "/v1/dealerships?limit=0", null },
        { "GET", "/v1/dealerships?cursor=!!", null },
        { "GET", "/v1/dealerships?limit=1&limit=2", null },
        { "GET", "/v1/availability", null },
        { "POST", "/v1/appointments", null },
        { "GET", "/v1/dealerships?limit=abc", "application/json" },
        { "GET", "/v1/dealerships?isActive=maybe", "application/json" },
        { "GET", "/v1/dealerships?limit=0", "application/json" },
        { "GET", "/v1/availability", "application/json" },
        { "POST", "/v1/appointments", "application/json" },
        { "GET", "/v1/dealerships?limit=abc", "application/problem+json" },
        { "GET", "/v1/dealerships?limit=abc", "*/*" },
    };

    [Theory]
    [MemberData(nameof(ValidationEndpoints))]
    public async Task EveryValidation400_IsApplicationProblemJson_WhateverTheAcceptHeader(string method, string url, string? accept)
    {
        using var factory = Factory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (method == "POST")
        {
            request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        }

        if (accept is not null)
        {
            request.Headers.TryAddWithoutValidation("Accept", accept);
        }

        using var response = await client.SendAsync(request);
        using var problem = await AssertProblem(response, HttpStatusCode.BadRequest, "validation_failed");

        AssertCleanErrors(problem).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task UnknownRoute_WhenTheClientOnlyAcceptsHtml_IsABodilessPlainText404_KnownLimit()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/does-not-exist");
        request.Headers.TryAddWithoutValidation("Accept", "text/html");

        using var response = await client.SendAsync(request);

        // Spec 010 "Outside the contract": the built-in writer cannot satisfy this Accept with JSON, so the status line is all there is.
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType?.MediaType.ShouldNotBe("application/problem+json");
    }
}
