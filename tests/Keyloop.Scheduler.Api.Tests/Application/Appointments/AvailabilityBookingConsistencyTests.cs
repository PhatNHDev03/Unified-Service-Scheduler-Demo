using System.Net;
using Keyloop.Scheduler.Api.Tests.Fixtures;
using Keyloop.Scheduler.Application.Availability;
using Keyloop.Scheduler.Application.Telemetry;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Domain.ValueObjects;
using Keyloop.Scheduler.Infrastructure.Mock;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Application.Appointments;

/// <summary>
/// Audit 003-7: "a start is listed by availability  &lt;=&gt;  booking it succeeds". For every service type and every 15-minute
/// start of one Saigon day with a mix of busy technicians and busy bays: a listed start books with <c>201</c> (a fresh vehicle),
/// a start that fits the opening hours but is not listed is refused as <c>409 no_resources_available</c> (a resource reason,
/// never a validation one), and a start that does not fit is <c>400 outside_opening_hours</c>.
/// </summary>
public sealed class AvailabilityBookingConsistencyTests
{
    private static readonly Guid Saigon = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Customer = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid FreshVehicle = Guid.Parse("33333333-3333-3333-3333-333333333334"); // CR-V: no appointments
    private static readonly DateTimeOffset Now = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Day = new(2027, 1, 12);

    // Saigon is UTC+7: local midnight of 12 Jan is 17:00Z on 11 Jan; opening 08:00-17:00 local is 01:00Z-10:00Z.
    private static readonly DateTimeOffset LocalMidnight = new(2027, 1, 11, 17, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Opens = new(2027, 1, 12, 1, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Closes = new(2027, 1, 12, 10, 0, 0, TimeSpan.Zero);

    private static Guid Tech(int n) => Guid.Parse($"66666666-6666-6666-6666-6666666666{n:00}");

    private static Guid Bay(int n) => Guid.Parse($"77777777-7777-7777-7777-7777777777{n:00}");

    private static Appointment Busy(Guid technician, Guid bay, int startHourUtc, int startMinuteUtc, int minutes)
    {
        var start = new DateTimeOffset(2027, 1, 12, startHourUtc, startMinuteUtc, 0, TimeSpan.Zero);
        return new Appointment(
            Guid.NewGuid(), Saigon, Customer, Guid.NewGuid(), Guid.NewGuid(), technician, bay,
            new TimeSlot(start, start.AddMinutes(minutes)), AppointmentStatus.Confirmed, MockSeedData.SeedTimestampUtc);
    }

    /// <summary>Both General bays busy 02:00-02:30Z (technicians free), the only Brake technician and the Lift bay busy at 04:00-05:30Z,
    /// the only EV technician busy 03:00-04:00Z (bay free), the only Alignment bay busy 06:00-07:00Z (technician free).</summary>
    private static List<Appointment> DayWithMixedBusyness() =>
    [
        Busy(Tech(67), Bay(1), 2, 0, 30),
        Busy(Tech(61), Bay(2), 2, 0, 30),
        Busy(Tech(61), Bay(3), 4, 0, 90),
        Busy(Tech(63), Bay(1), 3, 0, 60),
        Busy(Tech(62), Bay(4), 6, 0, 60),
    ];

    private static InMemorySchedulerStore Fresh() =>
        new(
            MockSeedData.CreateDealerships(),
            MockSeedData.CreateServiceTypes(),
            MockSeedData.CreateVehicles(),
            MockSeedData.CreateTechnicians(),
            MockSeedData.CreateServiceBays(),
            DayWithMixedBusyness(),
            MockSeedData.CreateCustomers());

    private static SchedulerTelemetry Telemetry() =>
        new(new System.Diagnostics.Metrics.Meter("unused"), new System.Diagnostics.ActivitySource("unused"));

    private static async Task<HashSet<DateTimeOffset>> Offered(Guid serviceTypeId)
    {
        var store = Fresh();
        var clock = new FixedClock(Now);
        var handler = new GetAvailabilityQueryHandler(
            new InMemoryDealershipRepository(store),
            new InMemoryServiceTypeRepository(store),
            new AvailabilitySearcher(
                new InMemoryTechnicianRepository(store),
                new InMemoryServiceBayRepository(store),
                new InMemoryAppointmentRepository(store),
                clock),
            Telemetry());

        var result = await handler.HandleAsync(new GetAvailabilityQuery(Saigon, serviceTypeId, Day));
        return result.Value.Slots.Select(s => s.StartUtc).ToHashSet();
    }

    public static IEnumerable<object[]> ServiceTypes() =>
        MockSeedData.CreateServiceTypes().Select(s => new object[] { s.Id.ToString() });

    [Theory]
    [MemberData(nameof(ServiceTypes))]
    public async Task EveryStartOfTheDay_IsListedExactlyWhenBookingItSucceeds(string serviceTypeText)
    {
        var serviceType = MockSeedData.CreateServiceTypes().Single(s => s.Id == Guid.Parse(serviceTypeText));
        var duration = TimeSpan.FromMinutes(serviceType.DurationMinutes);
        var offered = await Offered(serviceType.Id);
        var listedAndBooked = 0;
        var unlistedAndRefused = 0;

        for (var start = LocalMidnight; start < LocalMidnight.AddDays(1); start = start.AddMinutes(15))
        {
            var store = Fresh(); // each start is tried on its own copy of the same day
            var result = await BookingWorld.Handler(store, Telemetry()).HandleAsync(
                new(Saigon, Customer, FreshVehicle, serviceType.Id, start));
            var fitsOpeningHours = start >= Opens && start + duration <= Closes;

            if (!fitsOpeningHours)
            {
                result.IsSuccess.ShouldBeFalse($"{start:u} is outside the opening hours");
                result.Error!.Code.ShouldBe("outside_opening_hours", $"{start:u}");
                offered.ShouldNotContain(start);
            }
            else if (offered.Contains(start))
            {
                result.IsSuccess.ShouldBeTrue($"{serviceType.Name} at {start:u} is listed, so booking it must succeed");
                listedAndBooked++;
            }
            else
            {
                result.IsSuccess.ShouldBeFalse($"{serviceType.Name} at {start:u} is not listed, so booking it must be refused");
                result.Error!.Code.ShouldBe("no_resources_available", $"{start:u}: refused for a resource reason only");
                unlistedAndRefused++;
            }
        }

        // The test would be vacuous without both kinds of start for every service.
        listedAndBooked.ShouldBeGreaterThan(0);
        unlistedAndRefused.ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task OverHttp_SampleOfListedAndUnlistedStarts_AreBookedAndRefusedAccordingly()
    {
        // Brake Service (90 minutes): the only Brake technician is busy 02:00-02:30Z and 04:00-05:30Z, the only Lift bay 04:00-05:30Z.
        var brake = MockSeedData.CreateServiceTypes().Single(s => s.Name == "Brake Service").Id;
        var listed = new[] { new DateTimeOffset(2027, 1, 12, 2, 30, 0, TimeSpan.Zero), new DateTimeOffset(2027, 1, 12, 5, 30, 0, TimeSpan.Zero), Closes.AddMinutes(-90) };
        var unlisted = new[] { new DateTimeOffset(2027, 1, 12, 1, 15, 0, TimeSpan.Zero), new DateTimeOffset(2027, 1, 12, 4, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 1, 12, 5, 15, 0, TimeSpan.Zero) };

        foreach (var start in listed.Concat(unlisted))
        {
            using var factory = new SchedulerApiFactory(Fresh()) { Clock = new FixedClock(Now) };
            using var client = factory.CreateClient();
            var offered = await ApiTestHelpers.AvailableStarts(client, Saigon, brake);

            using var response = await ApiTestHelpers.PostBooking(client, Saigon, Customer, FreshVehicle, brake, start);

            if (listed.Contains(start))
            {
                offered.ShouldContain(start);
                response.StatusCode.ShouldBe(HttpStatusCode.Created, $"{start:u} is listed");
            }
            else
            {
                offered.ShouldNotContain(start);
                response.StatusCode.ShouldBe(HttpStatusCode.Conflict, $"{start:u} is not listed");
                using var body = await ApiTestHelpers.ReadJson(response);
                body.RootElement.GetProperty("code").GetString().ShouldBe("no_resources_available");
            }
        }
    }
}
