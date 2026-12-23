using System.Net;
using Keyloop.Scheduler.Api.Tests.Fixtures;
using Shouldly;
using static Keyloop.Scheduler.Api.Tests.Fixtures.ApiTestHelpers;

namespace Keyloop.Scheduler.Api.Tests.Api;

public sealed class CancelAppointmentContractTests
{
    private static async Task<Uri> Book(HttpClient client, Guid vehicle, Guid service, DateTimeOffset start, Guid? customer = null)
    {
        using var response = await PostBooking(client, Saigon, customer ?? Customer1, vehicle, service, start);
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return response.Headers.Location!;
    }

    [Fact]
    public async Task Delete_FutureAppointment_Returns204AndGetShowsCancelled()
    {
        using var factory = new SchedulerApiFactory { Clock = new FixedClock(Now) };
        using var client = factory.CreateClient();
        var location = await Book(client, Camry, OilChange, Utc(2));

        using var response = await client.DeleteAsync(location);
        using var fetched = await client.GetAsync(location);
        using var body = await ReadJson(fetched);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await response.Content.ReadAsStringAsync()).ShouldBeEmpty();
        body.RootElement.GetProperty("status").GetString().ShouldBe("Cancelled");
    }

    [Fact]
    public async Task Delete_SameAppointmentTwice_Returns204BothTimes()
    {
        using var factory = new SchedulerApiFactory { Clock = new FixedClock(Now) };
        using var client = factory.CreateClient();
        var location = await Book(client, Camry, OilChange, Utc(2));

        using var first = await client.DeleteAsync(location);
        using var second = await client.DeleteAsync(location);

        first.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        second.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Delete_UnknownId_Returns404WithProblemDetails()
    {
        using var factory = new SchedulerApiFactory { Clock = new FixedClock(Now) };
        using var client = factory.CreateClient();

        using var response = await client.DeleteAsync($"/v1/appointments/{Guid.NewGuid()}");
        using var body = await ReadJson(response);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        body.RootElement.GetProperty("code").GetString().ShouldBe("appointment_not_found");
    }

    [Fact]
    public async Task Delete_AppointmentThatHasStarted_Returns409AndKeepsItConfirmed()
    {
        var clock = new FixedClock(Now);
        using var factory = new SchedulerApiFactory { Clock = clock };
        using var client = factory.CreateClient();
        var location = await Book(client, Camry, OilChange, Utc(2));
        clock.UtcNow = Utc(2, 15); // the 02:00 appointment is now under way

        using var response = await client.DeleteAsync(location);
        using var body = await ReadJson(response);
        using var fetched = await client.GetAsync(location);
        using var fetchedBody = await ReadJson(fetched);

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        body.RootElement.GetProperty("code").GetString().ShouldBe("appointment_already_started");
        fetchedBody.RootElement.GetProperty("status").GetString().ShouldBe("Confirmed");
    }

    [Fact]
    public async Task Delete_CancelledAppointmentWhoseStartHasPassed_StillReturns204()
    {
        var clock = new FixedClock(Now);
        using var factory = new SchedulerApiFactory { Clock = clock };
        using var client = factory.CreateClient();
        var location = await Book(client, Camry, OilChange, Utc(2));
        (await client.DeleteAsync(location)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        clock.UtcNow = Utc(5);

        using var again = await client.DeleteAsync(location);

        again.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Delete_FreesTheOnlyLiftBayTechnicianAndAvailability()
    {
        using var factory = new SchedulerApiFactory { Clock = new FixedClock(Now) };
        using var client = factory.CreateClient();
        var location = await Book(client, Camry, BrakeService, Utc(3)); // Saigon has one Lift bay and one Brake technician
        using (var blocked = await PostBooking(client, Saigon, Customer1, CrV, BrakeService, Utc(3)))
        {
            blocked.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        }

        (await AvailableStarts(client, Saigon, BrakeService)).ShouldNotContain(Utc(3));

        (await client.DeleteAsync(location)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await AvailableStarts(client, Saigon, BrakeService)).ShouldContain(Utc(3));
        using var rebooked = await PostBooking(client, Saigon, Customer1, CrV, BrakeService, Utc(3));
        rebooked.StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Delete_FreesTheVehicleForAnOverlappingBooking()
    {
        using var factory = new SchedulerApiFactory { Clock = new FixedClock(Now) };
        using var client = factory.CreateClient();
        var location = await Book(client, Camry, OilChange, Utc(2));
        using (var overlapping = await PostBooking(client, Saigon, Customer1, Camry, OilChange, Utc(2, 15)))
        {
            overlapping.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        }

        (await client.DeleteAsync(location)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        using var again = await PostBooking(client, Saigon, Customer1, Camry, OilChange, Utc(2, 15));
        again.StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Delete_OnlyAffectsTheCancelledAppointment()
    {
        using var factory = new SchedulerApiFactory { Clock = new FixedClock(Now) };
        using var client = factory.CreateClient();
        var first = await Book(client, Camry, OilChange, Utc(2));
        var adjacent = await Book(client, CrV, OilChange, Utc(2, 30));

        (await client.DeleteAsync(first)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        using var other = await client.GetAsync(adjacent);
        using var body = await ReadJson(other);
        body.RootElement.GetProperty("status").GetString().ShouldBe("Confirmed");
    }

    [Fact]
    public async Task Delete_EightParallelRequestsForOneAppointment_AllReturn204()
    {
        using var factory = new SchedulerApiFactory { Clock = new FixedClock(Now) };
        using var client = factory.CreateClient();
        var location = await Book(client, Camry, OilChange, Utc(2));

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => client.DeleteAsync(location))));

        responses.ShouldAllBe(r => r.StatusCode == HttpStatusCode.NoContent);
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    [Fact]
    public async Task Delete_IsDocumentedInSwagger()
    {
        using var factory = new SchedulerApiFactory { Clock = new FixedClock(Now) };
        using var client = factory.CreateClient();

        var swagger = await client.GetStringAsync("/swagger/v1/swagger.json");

        using var document = System.Text.Json.JsonDocument.Parse(swagger);
        var responses = document.RootElement.GetProperty("paths").GetProperty("/v1/appointments/{id}")
            .GetProperty("delete").GetProperty("responses");
        responses.TryGetProperty("204", out _).ShouldBeTrue();
        responses.TryGetProperty("404", out _).ShouldBeTrue();
        responses.TryGetProperty("409", out _).ShouldBeTrue();
    }
}
