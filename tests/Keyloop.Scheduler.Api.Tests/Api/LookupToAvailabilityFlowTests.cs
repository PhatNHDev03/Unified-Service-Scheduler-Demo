using System.Net;
using Keyloop.Scheduler.Api.Tests.Fixtures;
using Shouldly;
using static Keyloop.Scheduler.Api.Tests.Fixtures.ApiTestHelpers;

namespace Keyloop.Scheduler.Api.Tests.Api;

/// <summary>
/// The read-only flow a client can follow today, step by step as in Swagger:
/// dealerships, service types, a customer's vehicles, then availability. With nothing booked every day is fully free.
/// </summary>
public sealed class LookupToAvailabilityFlowTests
{
    [Fact]
    public async Task ReadOnlyFlow_FromLookupsToAvailability_ShowsAFullFreeDayForEveryDealershipAndServiceType()
    {
        using var factory = new SchedulerApiFactory { Clock = new FixedClock(Now) };
        using var client = factory.CreateClient();

        using var dealershipsResponse = await client.GetAsync("/v1/dealerships");
        using var dealerships = await ReadJson(dealershipsResponse);
        var dealershipIds = dealerships.RootElement.GetProperty("items").EnumerateArray()
            .Select(d => d.GetProperty("id").GetGuid()).ToList();

        using var serviceTypesResponse = await client.GetAsync("/v1/service-types");
        using var serviceTypes = await ReadJson(serviceTypesResponse);
        var catalog = serviceTypes.RootElement.GetProperty("items").EnumerateArray()
            .Select(s => (Id: s.GetProperty("id").GetGuid(), Minutes: s.GetProperty("durationMinutes").GetInt32()))
            .ToList();

        using var vehiclesResponse = await client.GetAsync($"/v1/customers/{Customer1}/vehicles");
        using var vehicles = await ReadJson(vehiclesResponse);

        dealershipIds.ShouldBe([Saigon, London], ignoreOrder: true);
        catalog.Count.ShouldBe(4);
        vehicles.RootElement.GetProperty("items").GetArrayLength().ShouldBe(2);

        foreach (var dealershipId in dealershipIds)
        {
            foreach (var (serviceTypeId, minutes) in catalog)
            {
                var starts = await AvailableStarts(client, dealershipId, serviceTypeId);

                // Both seeded dealerships are open 9 hours; a start is free if the whole job fits before closing.
                starts.Count.ShouldBe((9 * 60 - minutes) / 15 + 1, $"dealership {dealershipId}, service {serviceTypeId}");
                starts.ShouldBe(starts.Order().ToList());
            }
        }
    }

    [Fact]
    public async Task ReadOnlyFlow_OnTheSameDayTwice_ReturnsTheSameSlots()
    {
        using var factory = new SchedulerApiFactory { Clock = new FixedClock(Now) };
        using var client = factory.CreateClient();

        var first = await AvailableStarts(client, Saigon, OilChange);
        var second = await AvailableStarts(client, Saigon, OilChange);

        second.ShouldBe(first); // reading never changes state
    }

    [Fact]
    public async Task ReadOnlyFlow_VehiclesOfAnotherCustomer_AreNotListed()
    {
        using var factory = new SchedulerApiFactory { Clock = new FixedClock(Now) };
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/v1/customers/{Customer2}/vehicles");
        using var body = await ReadJson(response);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        body.RootElement.GetProperty("items").EnumerateArray().Select(v => v.GetProperty("id").GetGuid())
            .ShouldBe([Vf8]);
    }
}
