using System.Net;
using Keyloop.Scheduler.Api.Tests.Fixtures;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Infrastructure.Mock;
using Shouldly;
using static Keyloop.Scheduler.Api.Tests.Fixtures.ApiTestHelpers;

namespace Keyloop.Scheduler.Api.Tests.Api;

/// <summary>
/// Spec 011 through the real HTTP pipeline on the deterministic seed: General work goes to the General-only technician
/// first, so a specialist stays free for specialist work. Every test boots its own factory, so each starts on a fresh day.
/// </summary>
public sealed class SpecialistLastSelectionTests
{
    private static readonly Guid SaigonBrakeTech = Guid.Parse("66666666-6666-6666-6666-666666666661");
    private static readonly Guid SaigonAlignmentTech = Guid.Parse("66666666-6666-6666-6666-666666666662");
    private static readonly Guid SaigonGeneralOnlyTech = Guid.Parse("66666666-6666-6666-6666-666666666667");
    private static readonly Guid LondonGeneralOnlyTech = Guid.Parse("66666666-6666-6666-6666-666666666668");

    private static SchedulerApiFactory Factory(InMemorySchedulerStore? store = null) =>
        store is null
            ? new SchedulerApiFactory { Clock = new FixedClock(Now) }
            : new SchedulerApiFactory(store) { Clock = new FixedClock(Now) };

    private static async Task<Guid> BookTechnician(
        HttpClient client, Guid dealership, Guid customer, Guid vehicle, Guid serviceType, DateTimeOffset start)
    {
        using var response = await PostBooking(client, dealership, customer, vehicle, serviceType, start);
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        using var body = await ReadJson(response);
        return body.RootElement.GetProperty("technicianId").GetGuid();
    }

    [Fact]
    public async Task Post_OilChangeThenBrakeAtTheSameTime_BothSucceedAndOilChangeTakesTheGeneralOnlyTechnician()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        // 02:00Z is 09:00 in Saigon. This is QA-M3: before spec 011 the Oil Change took the only Brake technician.
        var oilChangeTechnician = await BookTechnician(client, Saigon, Customer1, Camry, OilChange, Utc(2));
        var brakeTechnician = await BookTechnician(client, Saigon, Customer1, CrV, BrakeService, Utc(2));

        oilChangeTechnician.ShouldBe(SaigonGeneralOnlyTech);
        brakeTechnician.ShouldBe(SaigonBrakeTech);
    }

    [Fact]
    public async Task Post_BrakeThenOilChangeAtTheSameTime_OilChangeStillTakesTheGeneralOnlyTechnician()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        var brakeTechnician = await BookTechnician(client, Saigon, Customer1, CrV, BrakeService, Utc(2));
        var oilChangeTechnician = await BookTechnician(client, Saigon, Customer1, Camry, OilChange, Utc(2));

        brakeTechnician.ShouldBe(SaigonBrakeTech);
        oilChangeTechnician.ShouldBe(SaigonGeneralOnlyTech);
    }

    [Fact]
    public async Task Post_OilChangeAtLondon_TakesTheLondonGeneralOnlyTechnician()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        // London is UTC in January: 09:00Z is 09:00 local, inside 08:30-17:30.
        var technician = await BookTechnician(client, London, Customer1, Camry, OilChange, Utc(9));

        technician.ShouldBe(LondonGeneralOnlyTech);
    }

    [Fact]
    public async Task Post_TwoOilChangesAtTheSameTime_FirstGoesToTheGeneralOnlyTechnicianThenToTheBrakeSpecialistSoABrakeAtThatTimeGets409()
    {
        // Documented limit (HLD A11, spec 011): the General-only technician protects Brake against ONE concurrent General job
        // per slot. The seed has 2 General bays, so two simultaneous Oil Changes are the normal case: the second one takes An
        // (Bao is busy; among the equal idle specialists the lowest id, the only Brake technician) and a Brake then gets 409.
        using var factory = Factory();
        using var client = factory.CreateClient();

        var first = await BookTechnician(client, Saigon, Customer1, Camry, OilChange, Utc(2));
        var second = await BookTechnician(client, Saigon, Customer1, CrV, OilChange, Utc(2));
        using var brake = await PostBooking(client, Saigon, Customer2, Vf8, BrakeService, Utc(2));
        using var brakeBody = await ReadJson(brake);

        first.ShouldBe(SaigonGeneralOnlyTech);
        second.ShouldBe(SaigonBrakeTech); // everyone else has no work yet: fewest skills ties, lowest id wins
        brake.StatusCode.ShouldBe(HttpStatusCode.Conflict); // already caused by the SECOND job, not by a third
        brakeBody.RootElement.GetProperty("code").GetString().ShouldBe("no_resources_available");
    }

    [Fact]
    public async Task Post_ThirdConcurrentGeneralJob_TakesTheNextSpecialistInIdOrder_AlignmentAfterBrake()
    {
        // Among equal idle specialists the lowest id is used up first: Brake (…661), then Alignment (…662), then EV (…663).
        // Saigon has 2 General bays in the seed; a third one is added so that technicians, not bays, are the limit here.
        var store = new InMemorySchedulerStore(
            MockSeedData.CreateDealerships(),
            MockSeedData.CreateServiceTypes(),
            MockSeedData.CreateVehicles(),
            MockSeedData.CreateTechnicians(),
            [.. MockSeedData.CreateServiceBays(), new ServiceBay(Guid.NewGuid(), Saigon, "General Bay 3", BayType.General)],
            customers: MockSeedData.CreateCustomers());
        using var factory = Factory(store);
        using var client = factory.CreateClient();

        var first = await BookTechnician(client, Saigon, Customer1, Camry, OilChange, Utc(2));
        var second = await BookTechnician(client, Saigon, Customer1, CrV, OilChange, Utc(2));
        var third = await BookTechnician(client, Saigon, Customer2, Vf8, OilChange, Utc(2));

        first.ShouldBe(SaigonGeneralOnlyTech);
        second.ShouldBe(SaigonBrakeTech);
        third.ShouldBe(SaigonAlignmentTech);
    }

    [Fact]
    public async Task Post_SecondOilChangeLaterThatDay_GoesToASpecialistAndALaterBrakeGets409()
    {
        // PINS A DOCUMENTED, DELIBERATE LIMIT (user decision; HLD A11 and §5.1 step 5; spec 011), NOT A BUG:
        // the daily load comes first (fairness), so the General-only technician protects the specialists only while it is
        // no busier that day than they are. Oil Change 09:00 -> Bao (load 1); Oil Change 11:00 -> An (load 0, lowest id, the
        // only Brake technician); Brake 11:00 -> 409 although Bao is idle. "Fewest skills first" is the documented
        // alternative if specialist protection matters more; it is not built.
        using var factory = Factory();
        using var client = factory.CreateClient();

        var morning = await BookTechnician(client, Saigon, Customer1, Camry, OilChange, Utc(2)); // 09:00 local
        var later = await BookTechnician(client, Saigon, Customer1, CrV, OilChange, Utc(4)); // 11:00 local
        using var brake = await PostBooking(client, Saigon, Customer2, Vf8, BrakeService, Utc(4));
        using var brakeBody = await ReadJson(brake);

        morning.ShouldBe(SaigonGeneralOnlyTech);
        later.ShouldBe(SaigonBrakeTech);
        brake.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        brakeBody.RootElement.GetProperty("code").GetString().ShouldBe("no_resources_available");
    }

    [Fact]
    public async Task GetAvailability_AfterOneOilChange_StillOffersBrakeAtThatTimeAndOilChangeIsLimitedOnlyByBays()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();
        await BookTechnician(client, Saigon, Customer1, Camry, OilChange, Utc(2));

        var brakeStarts = await AvailableStarts(client, Saigon, BrakeService);
        var oilChangeStarts = await AvailableStarts(client, Saigon, OilChange);

        // One General bay and three other technicians are still free, so both services are offered at 09:00 local (02:00Z).
        brakeStarts.ShouldContain(Utc(2));
        oilChangeStarts.ShouldContain(Utc(2));

        // A second Oil Change takes the second General bay; now only bays limit General work (two technicians are still free).
        await BookTechnician(client, Saigon, Customer1, CrV, OilChange, Utc(2));
        var afterSecond = await AvailableStarts(client, Saigon, OilChange);

        afterSecond.ShouldNotContain(Utc(1, 45));
        afterSecond.ShouldNotContain(Utc(2));
        afterSecond.ShouldNotContain(Utc(2, 15));
        afterSecond.ShouldContain(Utc(1, 30)); // ends exactly when the bookings start
        afterSecond.ShouldContain(Utc(2, 30)); // starts exactly when they end
    }

    [Fact]
    public async Task GetAvailability_AfterTwoSimultaneousOilChanges_NoLongerOffersBrakeAtThatTimeAndOilChangeIsLimitedByBays()
    {
        // Audit 011-4: availability and booking agree when TECHNICIANS are the limit. Bao and An (the only Brake technician)
        // hold the two Oil Changes at 02:00Z. Brake is not offered while An is busy even though its Lift bay is free; a General
        // service is not offered either, because both General bays are busy (Khoa and Ha are free but cannot help without a bay).
        using var factory = Factory();
        using var client = factory.CreateClient();
        await BookTechnician(client, Saigon, Customer1, Camry, OilChange, Utc(2));
        await BookTechnician(client, Saigon, Customer1, CrV, OilChange, Utc(2));

        var brake = await AvailableStarts(client, Saigon, BrakeService);
        var oilChange = await AvailableStarts(client, Saigon, OilChange);
        var alignment = await AvailableStarts(client, Saigon, AlignmentService);

        // Brake takes 90 minutes: every start from 01:00Z to 02:15Z overlaps An's job (02:00-02:30Z).
        foreach (var overlapping in new[] { Utc(1), Utc(1, 15), Utc(1, 30), Utc(1, 45), Utc(2), Utc(2, 15) })
        {
            brake.ShouldNotContain(overlapping);
        }

        brake.ShouldContain(Utc(2, 30)); // starts exactly when An is free again
        oilChange.ShouldNotContain(Utc(2));
        alignment.ShouldContain(Utc(2)); // Khoa and the Alignment bay are untouched

        // Booking says the same thing: Brake at 02:00Z is refused for a resource reason, Alignment is accepted.
        using var brakeResponse = await PostBooking(client, Saigon, Customer2, Vf8, BrakeService, Utc(2));
        brakeResponse.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        using var brakeBody = await ReadJson(brakeResponse);
        brakeBody.RootElement.GetProperty("code").GetString().ShouldBe("no_resources_available");
        (await BookTechnician(client, Saigon, Customer2, Vf8, AlignmentService, Utc(2))).ShouldBe(SaigonAlignmentTech);
    }

    [Fact]
    public async Task Post_SixteenParallelOilChangesWithPlentyOfBays_AtMostOneBookingPerTechnicianAndThreeToFourWin()
    {
        // Saigon has 4 General-capable technicians (3 specialists + the General-only one); with 6 General bays the technicians
        // are the limit. NOT "exactly 4" (audit 011-2): the retry is bounded (BookAppointmentCommandHandler.MaxAttempts = 3),
        // and contenders that read the same state choose the same technician, so one winner per round is possible and a
        // request that lost all three rounds gets 409 although a fourth technician is free. A request that loses an attempt
        // lost it to a distinct, later commit each time, so whenever anyone is refused at least 3 requests have won; with
        // 4 technicians that leaves 3 or 4 winners, never fewer, never more.
        var vehicles = Enumerable.Range(1, 16)
            .Select(i => new Vehicle(Guid.NewGuid(), Customer1, $"KLSPECLAST{i:D7}", "Make", "Model", 2020))
            .ToList();
        var bays = Enumerable.Range(1, 6)
            .Select(i => new ServiceBay(Guid.NewGuid(), Saigon, $"General Bay {i}", BayType.General))
            .ToList();
        var store = new InMemorySchedulerStore(
            MockSeedData.CreateDealerships(),
            MockSeedData.CreateServiceTypes(),
            vehicles,
            MockSeedData.CreateTechnicians(),
            bays,
            customers: MockSeedData.CreateCustomers());
        using var factory = Factory(store);
        using var client = factory.CreateClient();

        var responses = await Task.WhenAll(vehicles.Select(v =>
            Task.Run(() => PostBooking(client, Saigon, Customer1, v.Id, OilChange, Utc(2)))));

        var created = responses.Count(r => r.StatusCode == HttpStatusCode.Created);
        created.ShouldBeInRange(3, 4);
        responses.Count(r => r.StatusCode == HttpStatusCode.Conflict).ShouldBe(16 - created); // nothing else: no 5xx
        var stored = store.SnapshotAppointments();
        stored.Count.ShouldBe(created);
        stored.Select(a => a.TechnicianId).Distinct().Count().ShouldBe(created);
        stored.Select(a => a.ServiceBayId).Distinct().Count().ShouldBe(created);
        stored.ShouldContain(a => a.TechnicianId == SaigonGeneralOnlyTech); // the first committer always read an empty day
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }
}
