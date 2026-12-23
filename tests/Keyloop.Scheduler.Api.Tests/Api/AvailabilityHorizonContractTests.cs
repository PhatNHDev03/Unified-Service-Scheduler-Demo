using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Keyloop.Scheduler.Api.Tests.Fixtures;
using Shouldly;
using static Keyloop.Scheduler.Api.Tests.Fixtures.ApiTestHelpers;

namespace Keyloop.Scheduler.Api.Tests.Api;

/// <summary>QA-L5: availability never advertises a slot that booking refuses with <c>start_out_of_range</c> (1 Jan 2100 UTC).</summary>
public sealed class AvailabilityHorizonContractTests
{
    private static readonly DateTimeOffset Bound = new(2100, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static SchedulerApiFactory Factory() => new() { Clock = new FixedClock(Now) };

    [Fact]
    public async Task GetAvailability_LastBookableDay_StillHasSlotsAndEveryOneOfThemIsBeforeTheBound()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        var starts = await AvailableStarts(client, Saigon, OilChange, "2099-12-31");

        starts.Count.ShouldBe(35);
        starts.ShouldAllBe(s => s < Bound);
    }

    [Fact]
    public async Task Post_TheLastAdvertisedSlotOfTheLastBookableDay_IsAccepted()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();
        var last = (await AvailableStarts(client, Saigon, OilChange, "2099-12-31")).Max();

        using var response = await PostBooking(client, Saigon, Customer1, Camry, OilChange, last);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Theory]
    [InlineData("2100-01-01")]
    [InlineData("2100-01-02")]
    [InlineData("2500-06-15")]
    [InlineData("9999-12-31")]
    public async Task GetAvailability_AtOrAfterTheBookingBound_Returns200WithNoSlots(string date)
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        foreach (var dealership in new[] { Saigon, London })
        {
            using var response = await client.GetAsync($"/v1/availability?dealershipId={dealership}&serviceTypeId={OilChange}&date={date}");
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

            response.StatusCode.ShouldBe(HttpStatusCode.OK, date);
            document.RootElement.GetProperty("date").GetString().ShouldBe(date);
            document.RootElement.GetProperty("slots").GetArrayLength().ShouldBe(0, $"{dealership} {date}");
        }
    }

    [Fact]
    public async Task GetAvailability_BeyondTheBound_StillValidatesTheReferencesFirst()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/v1/availability?dealershipId={Guid.NewGuid()}&serviceTypeId={OilChange}&date=9999-12-31");

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Post_TheFirstInstantOfTheBound_IsRefusedAsOutOfRange_SoAvailabilityIsRightToHideIt()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await PostBooking(client, London, Customer1, Camry, OilChange, new DateTimeOffset(2100, 1, 1, 9, 0, 0, TimeSpan.Zero));
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        document.RootElement.GetProperty("code").GetString().ShouldBe("start_out_of_range");
    }
}
