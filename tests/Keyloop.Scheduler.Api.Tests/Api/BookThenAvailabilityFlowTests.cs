using System.Net;
using Keyloop.Scheduler.Api.Tests.Fixtures;
using Shouldly;
using static Keyloop.Scheduler.Api.Tests.Fixtures.ApiTestHelpers;

namespace Keyloop.Scheduler.Api.Tests.Api;

/// <summary>The write flow end to end: look at the day, book, see the day change, hit the limit, get alternatives.</summary>
public sealed class BookThenAvailabilityFlowTests
{
    [Fact]
    public async Task BookingFlow_FillingBothBaysAtNineAm_RemovesExactlyTheOverlappingStartsAndOffersAlternatives()
    {
        using var factory = new SchedulerApiFactory { Clock = new FixedClock(Now) };
        using var client = factory.CreateClient();

        var before = await AvailableStarts(client, Saigon, OilChange);
        before.Count.ShouldBe(35);

        using var first = await PostBooking(client, Saigon, Customer1, Camry, OilChange, Utc(2));
        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await AvailableStarts(client, Saigon, OilChange)).Count.ShouldBe(35); // 4 technicians (Bao + 3 specialists), 2 General bays: still free

        using var second = await PostBooking(client, Saigon, Customer1, CrV, OilChange, Utc(2));
        second.StatusCode.ShouldBe(HttpStatusCode.Created);

        var after = await AvailableStarts(client, Saigon, OilChange);
        after.Count.ShouldBe(32); // both General bays busy 02:00-02:30
        before.Except(after).ShouldBe([Utc(1, 45), Utc(2), Utc(2, 15)]);
        after.ShouldContain(Utc(1, 30)); // adjacent: ends exactly at 02:00
        after.ShouldContain(Utc(2, 30)); // adjacent: starts exactly at 02:30

        using var third = await PostBooking(client, Saigon, Customer2, Vf8, OilChange, Utc(2));
        third.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        using var conflict = await ReadJson(third);
        var suggested = conflict.RootElement.GetProperty("suggestedSlots").EnumerateArray()
            .Select(s => s.GetProperty("startUtc").GetDateTimeOffset()).ToList();
        suggested.ShouldBe([Utc(1, 30), Utc(2, 30), Utc(1, 15)]);
        suggested.ShouldAllBe(s => after.Contains(s)); // every suggestion really is free

        using var alternative = await PostBooking(client, Saigon, Customer2, Vf8, OilChange, suggested[0]);
        alternative.StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task BookingFlow_TwoBookingsAtTheSameTime_UseDifferentTechniciansAndBays()
    {
        using var factory = new SchedulerApiFactory { Clock = new FixedClock(Now) };
        using var client = factory.CreateClient();

        using var first = await PostBooking(client, Saigon, Customer1, Camry, OilChange, Utc(2));
        using var second = await PostBooking(client, Saigon, Customer1, CrV, OilChange, Utc(2));
        using var firstBody = await ReadJson(first);
        using var secondBody = await ReadJson(second);

        firstBody.RootElement.GetProperty("technicianId").GetGuid()
            .ShouldNotBe(secondBody.RootElement.GetProperty("technicianId").GetGuid());
        firstBody.RootElement.GetProperty("serviceBayId").GetGuid()
            .ShouldNotBe(secondBody.RootElement.GetProperty("serviceBayId").GetGuid());
    }

    [Fact]
    public async Task BookingFlow_SingleResourceService_BlocksOnlyThatServiceTypeOnThatDay()
    {
        // Brake Service needs the only Lift bay and the only Brake & Suspension technician of the dealership.
        using var factory = new SchedulerApiFactory { Clock = new FixedClock(Now) };
        using var client = factory.CreateClient();

        using var booking = await PostBooking(client, Saigon, Customer1, Camry, BrakeService, Utc(3));
        booking.StatusCode.ShouldBe(HttpStatusCode.Created);

        var brake = await AvailableStarts(client, Saigon, BrakeService);
        var oil = await AvailableStarts(client, Saigon, OilChange);

        brake.ShouldNotContain(Utc(3));
        brake.ShouldNotContain(Utc(2)); // 02:00-03:30 overlaps 03:00-04:30
        brake.ShouldContain(Utc(1, 30)); // 01:30-03:00 ends exactly at 03:00
        oil.Count.ShouldBe(35); // General Service technicians and General bays are untouched
    }
}
