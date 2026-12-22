using System.Net;
using Keyloop.Scheduler.Api.Tests.Fixtures;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Api;

/// <summary>
/// Audit 003-4 / 001-8 over HTTP: opening hours that a clock change makes impossible close that one day. Availability answers
/// <c>200 slots: []</c> and booking answers <c>400 outside_opening_hours</c>; neither is a <c>500</c>.
/// </summary>
public sealed class ClockChangeContractTests
{
    private static SchedulerApiFactory FactoryWithHours(TimeOnly open, TimeOnly close) =>
        new(ZoneWorld.Store(ZoneWorld.DealershipIn("Europe/London", open, close))) { Clock = new FixedClock(ZoneWorld.Now) };

    [Theory]
    [InlineData(1, 30, 2, 0)]
    [InlineData(1, 30, 2, 30)]
    public async Task Get_OpeningHoursInsideTheSpringForwardGap_Returns200WithNoSlots(int openHour, int openMinute, int closeHour, int closeMinute)
    {
        using var factory = FactoryWithHours(new TimeOnly(openHour, openMinute), new TimeOnly(closeHour, closeMinute));
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(
            $"/v1/availability?dealershipId={ZoneWorld.DealershipId}&serviceTypeId={ZoneWorld.ServiceTypeId}&date=2027-03-28");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var body = await ApiTestHelpers.ReadJson(response);
        body.RootElement.GetProperty("slots").GetArrayLength().ShouldBe(0);
    }

    [Theory]
    [InlineData(1, 30, 2, 0)]
    [InlineData(1, 30, 2, 30)]
    public async Task Post_OpeningHoursInsideTheSpringForwardGap_Returns400OutsideOpeningHours(int openHour, int openMinute, int closeHour, int closeMinute)
    {
        using var factory = FactoryWithHours(new TimeOnly(openHour, openMinute), new TimeOnly(closeHour, closeMinute));
        using var client = factory.CreateClient();

        using var response = await ApiTestHelpers.PostBooking(
            client, ZoneWorld.DealershipId, ZoneWorld.CustomerId, ZoneWorld.Vehicle(1), ZoneWorld.ServiceTypeId,
            ZoneWorld.Utc(2027, 3, 28, 1, 30));

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using var body = await ApiTestHelpers.ReadJson(response);
        body.RootElement.GetProperty("code").GetString().ShouldBe("outside_opening_hours");
    }
}
