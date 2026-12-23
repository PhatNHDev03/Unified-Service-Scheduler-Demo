using System.Net;
using System.Net.Http.Json;
using Keyloop.Scheduler.Api.Tests.Fixtures;
using Keyloop.Scheduler.Application.Telemetry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Shouldly;
using static Keyloop.Scheduler.Api.Tests.Fixtures.ApiTestHelpers;

namespace Keyloop.Scheduler.Api.Tests.Api;

/// <summary>
/// Review finding 006-L4: a <c>400</c> the controller used to answer on its own (the <c>Idempotency-Key</c> header sent
/// twice) is logged and counted like every other rejected booking.
/// </summary>
public sealed class RejectedBeforeTheHandlerTests
{
    [Fact]
    public async Task Post_KeyHeaderSentTwice_IsLoggedAsBookingRejectedAndCountedAsInvalid()
    {
        using var probe = new TelemetryProbe();
        var logs = new CapturingLoggerProvider();
        using var factory = new SchedulerApiFactory
        {
            Clock = new FixedClock(Now),
            ConfigureLogging = logging => logging.AddProvider(logs),
            ConfigureTestServices = services =>
            {
                services.RemoveAll<SchedulerTelemetry>();
                services.AddSingleton(probe.Telemetry);
            },
        };
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/appointments")
        {
            Content = JsonContent.Create(new
            {
                dealershipId = Saigon, customerId = Customer1, vehicleId = Camry, serviceTypeId = OilChange,
                startUtc = "2027-01-12T02:00:00Z",
            }),
        };
        request.Headers.TryAddWithoutValidation("Idempotency-Key", ["first-key", "second-key"]);

        using var response = await client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var entry = logs.Entries.Where(e => e.EventId.Name == "BookingRejected").ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Information);
        entry.Values["Code"].ShouldBe("invalid_idempotency_key");
        entry.Message.ShouldNotContain("first-key");
        probe.Sum("booking_attempts_total", ("result", "invalid")).ShouldBe(1);
        probe.Sum("booking_attempts_total").ShouldBe(1);
    }
}
