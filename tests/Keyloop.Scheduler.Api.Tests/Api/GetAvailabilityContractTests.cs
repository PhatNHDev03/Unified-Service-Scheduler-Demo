using System.Net;
using System.Text.Json;
using Keyloop.Scheduler.Api.Tests.Fixtures;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Domain.ValueObjects;
using Keyloop.Scheduler.Infrastructure.Mock;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Api;

public sealed class GetAvailabilityContractTests
{
    private const string Saigon = "11111111-1111-1111-1111-111111111111";
    private const string OilChange = "44444444-4444-4444-4444-444444444444";
    private const string BrakeService = "44444444-4444-4444-4444-444444444445";

    private static readonly string[] RootKeys = ["dealershipId", "serviceTypeId", "date", "timeZone", "durationMinutes", "slots"];
    private static readonly string[] SlotKeys = ["startUtc", "endUtc"];

    private static readonly DateTimeOffset BeforeTheDay = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static SchedulerApiFactory Factory(InMemorySchedulerStore? store = null, DateTimeOffset? now = null)
    {
        var clock = new FixedClock(now ?? BeforeTheDay);
        return store is null
            ? new SchedulerApiFactory { Clock = clock }
            : new SchedulerApiFactory(store) { Clock = clock };
    }

    private static string Url(string dealershipId = Saigon, string serviceTypeId = OilChange, string date = "2027-01-12") =>
        $"/v1/availability?dealershipId={dealershipId}&serviceTypeId={serviceTypeId}&date={date}";

    private static async Task<JsonDocument> Read(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync());

    private static DateTimeOffset Utc(int hour, int minute) => new(2027, 1, 12, hour, minute, 0, TimeSpan.Zero);

    [Fact]
    public async Task GetAvailability_SeededSaigonOilChange_Returns200WithTheDocumentedShapeAndAFullDayOfSlots()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(Url());
        using var document = await Read(response);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/json");
        var root = document.RootElement;
        root.EnumerateObject().Select(p => p.Name).ShouldBe(RootKeys, ignoreOrder: true);
        root.GetProperty("dealershipId").GetString().ShouldBe(Saigon);
        root.GetProperty("serviceTypeId").GetString().ShouldBe(OilChange);
        root.GetProperty("date").GetString().ShouldBe("2027-01-12");
        root.GetProperty("timeZone").GetString().ShouldBe("Asia/Ho_Chi_Minh");
        root.GetProperty("durationMinutes").GetInt32().ShouldBe(30);

        var slots = root.GetProperty("slots");
        slots.GetArrayLength().ShouldBe(35);
        slots[0].EnumerateObject().Select(p => p.Name).ShouldBe(SlotKeys, ignoreOrder: true);
        slots[0].GetProperty("startUtc").GetString().ShouldBe("2027-01-12T01:00:00Z"); // "Z", as in the HLD example
        slots[0].GetProperty("startUtc").GetDateTimeOffset().ShouldBe(Utc(1, 0));
        slots[0].GetProperty("endUtc").GetDateTimeOffset().ShouldBe(Utc(1, 30));
        slots[34].GetProperty("startUtc").GetDateTimeOffset().ShouldBe(Utc(9, 30));
        slots[34].GetProperty("endUtc").GetDateTimeOffset().ShouldBe(Utc(10, 0));
    }

    [Fact]
    public async Task GetAvailability_NinetyMinuteBrakeService_LastSlotStillEndsAtClosing()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(Url(serviceTypeId: BrakeService));
        using var document = await Read(response);

        var slots = document.RootElement.GetProperty("slots");
        document.RootElement.GetProperty("durationMinutes").GetInt32().ShouldBe(90);
        slots[slots.GetArrayLength() - 1].GetProperty("startUtc").GetDateTimeOffset().ShouldBe(Utc(8, 30));
        slots[slots.GetArrayLength() - 1].GetProperty("endUtc").GetDateTimeOffset().ShouldBe(Utc(10, 0));
    }

    [Fact]
    public async Task GetAvailability_OnlyLiftBayBooked_RemovesOverlappingBrakeSlotsAndKeepsAdjacentOnes()
    {
        // Saigon has exactly one Lift bay and one Brake & Suspension technician (seed 008).
        var booking = new Appointment(
            Guid.NewGuid(),
            Guid.Parse(Saigon),
            Guid.Parse("22222222-2222-2222-2222-222222222222"),
            Guid.Parse("33333333-3333-3333-3333-333333333333"),
            Guid.Parse(BrakeService),
            Guid.Parse("66666666-6666-6666-6666-666666666661"),
            Guid.Parse("77777777-7777-7777-7777-777777777703"),
            new TimeSlot(Utc(3, 0), Utc(4, 30)),
            AppointmentStatus.Confirmed,
            BeforeTheDay);
        var store = new InMemorySchedulerStore(
            MockSeedData.CreateDealerships(),
            MockSeedData.CreateServiceTypes(),
            technicians: MockSeedData.CreateTechnicians(),
            serviceBays: MockSeedData.CreateServiceBays(),
            appointments: [booking]);
        using var factory = Factory(store);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(Url(serviceTypeId: BrakeService));
        using var document = await Read(response);

        var starts = document.RootElement.GetProperty("slots").EnumerateArray()
            .Select(s => s.GetProperty("startUtc").GetDateTimeOffset())
            .ToList();
        starts.ShouldNotContain(Utc(2, 0)); // 02:00-03:30 overlaps the booking
        starts.ShouldNotContain(Utc(3, 0));
        starts.ShouldNotContain(Utc(4, 15));
        starts.ShouldContain(Utc(1, 30)); // 01:30-03:00 ends exactly at the booking start
        starts.ShouldContain(Utc(4, 30)); // starts exactly when the booking ends
    }

    [Fact]
    public async Task GetAvailability_PastDate_Returns200WithEmptySlots()
    {
        using var factory = Factory(now: new DateTimeOffset(2027, 2, 1, 0, 0, 0, TimeSpan.Zero));
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(Url());
        using var document = await Read(response);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        document.RootElement.GetProperty("slots").GetArrayLength().ShouldBe(0);
    }

    [Theory]
    [InlineData("/v1/availability")]
    [InlineData("/v1/availability?dealershipId=11111111-1111-1111-1111-111111111111&serviceTypeId=44444444-4444-4444-4444-444444444444")]
    [InlineData("/v1/availability?serviceTypeId=44444444-4444-4444-4444-444444444444&date=2027-01-12")]
    [InlineData("/v1/availability?dealershipId=11111111-1111-1111-1111-111111111111&date=2027-01-12")]
    [InlineData("/v1/availability?dealershipId=not-a-guid&serviceTypeId=44444444-4444-4444-4444-444444444444&date=2027-01-12")]
    [InlineData("/v1/availability?dealershipId=11111111-1111-1111-1111-111111111111&serviceTypeId=44444444-4444-4444-4444-444444444444&date=2027-13-45")]
    [InlineData("/v1/availability?dealershipId=11111111-1111-1111-1111-111111111111&serviceTypeId=44444444-4444-4444-4444-444444444444&date=12-01-2027")]
    public async Task GetAvailability_MissingOrMalformedParameter_Returns400(string url)
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(url);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task GetAvailability_UnknownDealership_Returns404()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(Url(dealershipId: "99999999-9999-9999-9999-999999999999"));

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task GetAvailability_UnknownServiceType_Returns404()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(Url(serviceTypeId: "99999999-9999-9999-9999-999999999999"));

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task SwaggerJson_DescribesAvailabilityRoute()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/swagger/v1/swagger.json");
        using var swagger = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        var get = swagger.RootElement.GetProperty("paths").GetProperty("/v1/availability").GetProperty("get");
        get.GetProperty("responses").TryGetProperty("200", out _).ShouldBeTrue();
        get.GetProperty("responses").TryGetProperty("404", out _).ShouldBeTrue();
    }
}
