using System.Net;
using Keyloop.Scheduler.Api.Tests.Fixtures;
using Keyloop.Scheduler.Infrastructure.Mock;
using Microsoft.Extensions.Logging;
using Shouldly;
using static Keyloop.Scheduler.Api.Tests.Fixtures.ApiTestHelpers;

namespace Keyloop.Scheduler.Api.Tests.Api;

/// <summary>Spec 006 logs: named events carrying ids, conflicts at Information, and never any personal data.</summary>
public sealed class LoggingTests
{
    private static SchedulerApiFactory Factory(CapturingLoggerProvider logs) => new()
    {
        Clock = new FixedClock(Now),
        ConfigureLogging = logging => logging.AddProvider(logs),
    };

    [Fact]
    public async Task Booking_LogsBookingConfirmedWithTheIds()
    {
        var logs = new CapturingLoggerProvider();
        using var factory = Factory(logs);
        using var client = factory.CreateClient();

        using var response = await PostBooking(client, Saigon, Customer1, Camry, OilChange, Utc(2));
        using var body = await ReadJson(response);

        var entry = logs.Entries.Where(e => e.EventId.Name == "BookingConfirmed").ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Information);
        entry.Values["DealershipId"].ShouldBe(Saigon);
        entry.Values["AppointmentId"].ShouldBe(body.RootElement.GetProperty("id").GetGuid());
        entry.Values.ShouldContainKey("TechnicianId");
        entry.Values.ShouldContainKey("ServiceBayId");
    }

    [Fact]
    public async Task Booking_Conflict_IsLoggedAsBookingRejectedAtInformationNotError()
    {
        var logs = new CapturingLoggerProvider();
        using var factory = Factory(logs);
        using var client = factory.CreateClient();
        (await PostBooking(client, Saigon, Customer1, Camry, OilChange, Utc(2))).Dispose();

        using var conflict = await PostBooking(client, Saigon, Customer1, Camry, OilChange, Utc(2, 15));

        conflict.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var entry = logs.Entries.Where(e => e.EventId.Name == "BookingRejected").ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Information);
        entry.Values["Code"].ShouldBe("vehicle_already_booked");
        entry.Values["DealershipId"].ShouldBe(Saigon);
        // Only the application's own categories: TestServer has no https port, so the framework logs its own redirect warning.
        logs.Entries.Where(e => e.Category.StartsWith("Keyloop.", StringComparison.Ordinal) && e.Level >= LogLevel.Warning)
            .Select(e => $"{e.Category}: {e.Message}").ShouldBeEmpty();
    }

    [Fact]
    public async Task Booking_ReplayWithTheSameKey_LogsBookingReplayedNotASecondBookingConfirmed()
    {
        var logs = new CapturingLoggerProvider();
        using var factory = Factory(logs);
        using var client = factory.CreateClient();

        async Task<HttpResponseMessage> PostWithKey()
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/appointments")
            {
                Content = System.Net.Http.Json.JsonContent.Create(new
                {
                    dealershipId = Saigon, customerId = Customer1, vehicleId = Camry, serviceTypeId = OilChange, startUtc = "2027-01-12T02:00:00Z",
                }),
            };
            request.Headers.TryAddWithoutValidation("Idempotency-Key", "log-key-1");
            return await client.SendAsync(request);
        }

        using var first = await PostWithKey();
        using var replay = await PostWithKey();
        using var firstBody = await ReadJson(first);

        replay.StatusCode.ShouldBe(HttpStatusCode.Created);
        replay.Headers.Location.ShouldBe(first.Headers.Location);
        logs.Entries.Where(e => e.EventId.Name == "BookingConfirmed").ShouldHaveSingleItem();
        var replayed = logs.Entries.Where(e => e.EventId.Name == "BookingReplayed").ShouldHaveSingleItem();
        replayed.Level.ShouldBe(LogLevel.Information);
        replayed.Values["AppointmentId"].ShouldBe(firstBody.RootElement.GetProperty("id").GetGuid());
        replayed.Values["DealershipId"].ShouldBe(Saigon);
        replayed.Message.ShouldNotContain("log-key-1"); // ids only: the key is the client's secret-ish token, not logged
    }

    [Fact]
    public async Task Cancel_LogsAppointmentCancelledAndCancelRejected()
    {
        var logs = new CapturingLoggerProvider();
        var clock = new FixedClock(Now);
        using var factory = new SchedulerApiFactory { Clock = clock, ConfigureLogging = l => l.AddProvider(logs) };
        using var client = factory.CreateClient();
        using var booked = await PostBooking(client, Saigon, Customer1, Camry, OilChange, Utc(2));
        using var bookedBody = await ReadJson(booked);
        var bookedId = bookedBody.RootElement.GetProperty("id").GetGuid();
        (await client.DeleteAsync(booked.Headers.Location)).Dispose();
        (await client.DeleteAsync($"/v1/appointments/{Guid.NewGuid()}")).Dispose();

        var cancelled = logs.Entries.Single(e => e.EventId.Name == "AppointmentCancelled");
        cancelled.Values["AppointmentId"].ShouldBe(bookedId);
        cancelled.Values["DealershipId"].ShouldBe(Saigon);
        var rejected = logs.Entries.Single(e => e.EventId.Name == "CancelRejected");
        rejected.Values["Code"].ShouldBe("appointment_not_found");
        rejected.Level.ShouldBe(LogLevel.Information);
        rejected.Values.ShouldNotContainKey("DealershipId"); // unknown appointment: the dealership is unknown too
    }

    [Fact]
    public async Task Logs_NeverContainPersonalData()
    {
        var logs = new CapturingLoggerProvider();
        using var factory = Factory(logs);
        using var client = factory.CreateClient();
        using var booked = await PostBooking(client, Saigon, Customer1, Camry, OilChange, Utc(2));
        (await PostBooking(client, Saigon, Customer1, Camry, OilChange, Utc(2, 15))).Dispose();
        (await client.DeleteAsync(booked.Headers.Location)).Dispose();
        (await client.GetAsync($"/v1/customers/{Customer1}/vehicles")).Dispose();

        var sensitive = MockSeedData.CreateCustomers()
            .SelectMany(c => new[] { c.Name, c.Email, c.Phone })
            .Concat(MockSeedData.CreateVehicles().Select(v => v.Vin))
            .ToList();
        sensitive.ShouldNotBeEmpty();
        foreach (var entry in logs.Entries)
        {
            // The attached exception is written to the log in full, so it is searched too (review finding 006-L5).
            var text = $"{entry.Message} {string.Join(" ", entry.Values.Select(v => $"{v.Key}={v.Value}"))} {entry.Exception}";
            foreach (var secret in sensitive)
            {
                text.ShouldNotContain(secret, Case.Insensitive, $"{entry.Category}: {entry.Message}");
            }
        }
    }
}
