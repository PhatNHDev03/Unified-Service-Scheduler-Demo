using System.Net.Http.Json;
using System.Text.Json;

namespace Keyloop.Scheduler.Api.Tests.Fixtures;

public static class ApiTestHelpers
{
    public static readonly Guid Saigon = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid London = Guid.Parse("11111111-1111-1111-1111-111111111112");
    public static readonly Guid Customer1 = Guid.Parse("22222222-2222-2222-2222-222222222222");
    public static readonly Guid Customer2 = Guid.Parse("22222222-2222-2222-2222-222222222223");
    public static readonly Guid Camry = Guid.Parse("33333333-3333-3333-3333-333333333333");
    public static readonly Guid CrV = Guid.Parse("33333333-3333-3333-3333-333333333334");
    public static readonly Guid Vf8 = Guid.Parse("33333333-3333-3333-3333-333333333335");
    public static readonly Guid OilChange = Guid.Parse("44444444-4444-4444-4444-444444444444");
    public static readonly Guid BrakeService = Guid.Parse("44444444-4444-4444-4444-444444444445");
    public static readonly Guid AlignmentService = Guid.Parse("44444444-4444-4444-4444-444444444446");

    /// <summary>A fixed "now" well before the test dates, so booking in January 2027 is always in the future.</summary>
    public static readonly DateTimeOffset Now = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static DateTimeOffset Utc(int hour, int minute = 0, int day = 12) =>
        new(2027, 1, day, hour, minute, 0, TimeSpan.Zero);

    public static Task<HttpResponseMessage> PostBooking(
        HttpClient client,
        Guid dealershipId,
        Guid customerId,
        Guid vehicleId,
        Guid serviceTypeId,
        DateTimeOffset start) =>
        client.PostAsJsonAsync("/v1/appointments", new
        {
            dealershipId,
            customerId,
            vehicleId,
            serviceTypeId,
            startUtc = start.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
        });

    public static async Task<JsonDocument> ReadJson(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync());

    public static async Task<List<DateTimeOffset>> AvailableStarts(
        HttpClient client, Guid dealershipId, Guid serviceTypeId, string date = "2027-01-12")
    {
        using var response = await client.GetAsync(
            $"/v1/availability?dealershipId={dealershipId}&serviceTypeId={serviceTypeId}&date={date}");
        using var document = await ReadJson(response);
        return document.RootElement.GetProperty("slots").EnumerateArray()
            .Select(s => s.GetProperty("startUtc").GetDateTimeOffset())
            .ToList();
    }
}
