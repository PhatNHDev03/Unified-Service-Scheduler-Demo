using System.Net;
using Keyloop.Scheduler.Api.Tests.Fixtures;
using Keyloop.Scheduler.Application.Abstractions.Booking;
using Keyloop.Scheduler.Infrastructure.Mock;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using static Keyloop.Scheduler.Api.Tests.Fixtures.ApiTestHelpers;

namespace Keyloop.Scheduler.Api.Tests.Api;

/// <summary>Audit 001-3 over HTTP: three lost races answer <c>409 booking_contention</c> with the same <c>suggestedSlots</c> as a full slot.</summary>
public sealed class BookingContentionContractTests
{
    /// <summary>The store's own booking session, except that the first three commits of each request lose a race.</summary>
    private static SchedulerApiFactory FactoryThatAlwaysLosesTheRace() => new()
    {
        Clock = new FixedClock(Now),
        ConfigureTestServices = services =>
        {
            services.RemoveAll<IBookingSessionFactory>();
            services.AddScoped<IBookingSessionFactory>(sp =>
            {
                var store = sp.GetRequiredService<InMemorySchedulerStore>();
                return new LosingRaceBookingSessionFactory(
                    new InMemoryBookingSessionFactory(store), store, losses: 3, constraint: null);
            });
        },
    };

    [Fact]
    public async Task Post_ThreeLostRaces_Returns409ContentionWithAtMostThreeFreeSuggestedSlots()
    {
        using var factory = FactoryThatAlwaysLosesTheRace();
        using var client = factory.CreateClient();
        var offered = await AvailableStarts(client, Saigon, OilChange);

        using var response = await PostBooking(client, Saigon, Customer1, Camry, OilChange, Utc(2));

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        using var body = await ReadJson(response);
        body.RootElement.GetProperty("code").GetString().ShouldBe("booking_contention");
        var suggested = body.RootElement.GetProperty("suggestedSlots").EnumerateArray()
            .Select(s => s.GetProperty("startUtc").GetDateTimeOffset()).ToList();
        suggested.ShouldAllBe(s => offered.Contains(s)); // every suggestion is a start that availability lists as free
        suggested.Count.ShouldBe(3);
    }
}
