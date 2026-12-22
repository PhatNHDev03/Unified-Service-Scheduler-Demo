using Keyloop.Scheduler.Api.Tests.Fixtures;
using Keyloop.Scheduler.Application.Availability;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Domain.ValueObjects;
using Keyloop.Scheduler.Infrastructure.Mock;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Application.Availability;

/// <summary>Handler tests run against the in-memory store so filtering, time zones and the calculator are exercised together.</summary>
public sealed class GetAvailabilityQueryHandlerTests
{
    private static readonly Guid SaigonId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid LondonId = Guid.Parse("11111111-1111-1111-1111-111111111112");
    private static readonly Guid SkillId = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid OtherSkillId = Guid.Parse("55555555-5555-5555-5555-555555555556");
    private static readonly Guid ServiceTypeId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid TechId = Guid.Parse("66666666-6666-6666-6666-666666666661");
    private static readonly Guid BayId = Guid.Parse("77777777-7777-7777-7777-777777777701");
    private static readonly Guid CustomerId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid VehicleId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private static readonly DateTimeOffset Created = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset BeforeTheDay = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Day = new(2027, 1, 12);

    private static Dealership Saigon(bool isActive = true) => new(
        SaigonId, "Saigon", "1 Street", "Asia/Ho_Chi_Minh", new TimeOnly(8, 0), new TimeOnly(17, 0), Created, isActive);

    private static Dealership London() => new(
        LondonId, "London", "2 Street", "Europe/London", new TimeOnly(9, 0), new TimeOnly(17, 0), Created);

    private static ServiceType OilChange(int minutes = 30) =>
        new(ServiceTypeId, "Oil Change", minutes, SkillId, BayType.General);

    private static Technician Tech(Guid? dealershipId = null, Guid? skillId = null, bool isActive = true, Guid? id = null) =>
        new(id ?? TechId, dealershipId ?? SaigonId, "Tech", [skillId ?? SkillId], isActive);

    private static ServiceBay Bay(Guid? dealershipId = null, BayType type = BayType.General, bool isActive = true, Guid? id = null) =>
        new(id ?? BayId, dealershipId ?? SaigonId, "Bay", type, isActive);

    private static Appointment Booking(Guid dealershipId, TimeSlot slot, Guid? technicianId = null, Guid? bayId = null) =>
        new(Guid.NewGuid(), dealershipId, CustomerId, VehicleId, ServiceTypeId, technicianId ?? TechId, bayId ?? BayId,
            slot, AppointmentStatus.Confirmed, Created);

    private static GetAvailabilityQueryHandler Handler(
        InMemorySchedulerStore store,
        DateTimeOffset? now = null,
        Keyloop.Scheduler.Application.Telemetry.SchedulerTelemetry? telemetry = null)
    {
        var clock = new FixedClock(now ?? BeforeTheDay);
        return new GetAvailabilityQueryHandler(
            new InMemoryDealershipRepository(store),
            new InMemoryServiceTypeRepository(store),
            new AvailabilitySearcher(
                new InMemoryTechnicianRepository(store),
                new InMemoryServiceBayRepository(store),
                new InMemoryAppointmentRepository(store),
                clock),
            telemetry ?? new Keyloop.Scheduler.Application.Telemetry.SchedulerTelemetry(
                new System.Diagnostics.Metrics.Meter("unused"), new System.Diagnostics.ActivitySource("unused")));
    }

    private static InMemorySchedulerStore Store(
        IEnumerable<Dealership> dealerships,
        ServiceType? serviceType = null,
        IEnumerable<Technician>? technicians = null,
        IEnumerable<ServiceBay>? bays = null,
        IEnumerable<Appointment>? appointments = null) =>
        new(dealerships, [serviceType ?? OilChange()], technicians: technicians, serviceBays: bays, appointments: appointments);

    private static GetAvailabilityQuery Query(Guid? dealershipId = null, DateOnly? date = null) =>
        new(dealershipId ?? SaigonId, ServiceTypeId, date ?? Day);

    [Fact]
    public async Task HandleAsync_SaigonDay_ConvertsOpeningHoursFromTheDealershipTimeZoneToUtc()
    {
        var handler = Handler(Store([Saigon()], technicians: [Tech()], bays: [Bay()]));

        var result = await handler.HandleAsync(Query());

        result.IsSuccess.ShouldBeTrue();
        var availability = result.Value;
        availability.DealershipId.ShouldBe(SaigonId);
        availability.ServiceTypeId.ShouldBe(ServiceTypeId);
        availability.Date.ShouldBe(Day);
        availability.TimeZone.ShouldBe("Asia/Ho_Chi_Minh");
        availability.DurationMinutes.ShouldBe(30);
        availability.Slots.Count.ShouldBe(35);
        availability.Slots[0].ShouldBe(new SlotDto(Utc(2027, 1, 12, 1, 0), Utc(2027, 1, 12, 1, 30)));
        availability.Slots[^1].ShouldBe(new SlotDto(Utc(2027, 1, 12, 9, 30), Utc(2027, 1, 12, 10, 0)));
    }

    [Fact]
    public async Task HandleAsync_LondonWinter_LocalTimeEqualsUtc()
    {
        var handler = Handler(Store(
            [London()], technicians: [Tech(LondonId)], bays: [Bay(LondonId)]));

        var result = await handler.HandleAsync(Query(LondonId));

        result.Value.Slots[0].StartUtc.ShouldBe(Utc(2027, 1, 12, 9, 0));
        result.Value.Slots[^1].EndUtc.ShouldBe(Utc(2027, 1, 12, 17, 0));
    }

    [Fact]
    public async Task HandleAsync_LondonSummer_OpeningHoursAreOneHourEarlierInUtc()
    {
        var handler = Handler(Store(
            [London()], technicians: [Tech(LondonId)], bays: [Bay(LondonId)]));

        var result = await handler.HandleAsync(Query(LondonId, new DateOnly(2027, 7, 12)));

        result.Value.Slots[0].StartUtc.ShouldBe(Utc(2027, 7, 12, 8, 0)); // 09:00 BST
        result.Value.Slots[^1].EndUtc.ShouldBe(Utc(2027, 7, 12, 16, 0)); // 17:00 BST
    }

    [Fact]
    public async Task HandleAsync_ConfirmedBookingOfTheOnlyTechnician_RemovesOverlappingSlots()
    {
        var booking = Booking(SaigonId, new TimeSlot(Utc(2027, 1, 12, 2, 0), Utc(2027, 1, 12, 3, 0)));
        var handler = Handler(Store([Saigon()], technicians: [Tech()], bays: [Bay()], appointments: [booking]));

        var result = await handler.HandleAsync(Query());

        var starts = result.Value.Slots.Select(s => s.StartUtc).ToList();
        starts.ShouldNotContain(Utc(2027, 1, 12, 1, 45)); // 01:45-02:15 overlaps
        starts.ShouldNotContain(Utc(2027, 1, 12, 2, 30));
        starts.ShouldContain(Utc(2027, 1, 12, 1, 30)); // ends exactly at 02:00
        starts.ShouldContain(Utc(2027, 1, 12, 3, 0)); // starts exactly at 03:00
    }

    [Fact]
    public async Task HandleAsync_TechnicianWithoutTheRequiredSkill_IsIgnored()
    {
        var handler = Handler(Store([Saigon()], technicians: [Tech(skillId: OtherSkillId)], bays: [Bay()]));

        var result = await handler.HandleAsync(Query());

        result.IsSuccess.ShouldBeTrue();
        result.Value.Slots.ShouldBeEmpty();
    }

    [Fact]
    public async Task HandleAsync_InactiveTechnician_IsIgnored()
    {
        var handler = Handler(Store([Saigon()], technicians: [Tech(isActive: false)], bays: [Bay()]));

        (await handler.HandleAsync(Query())).Value.Slots.ShouldBeEmpty();
    }

    [Fact]
    public async Task HandleAsync_TechnicianOfAnotherDealership_IsIgnored()
    {
        var handler = Handler(Store([Saigon(), London()], technicians: [Tech(LondonId)], bays: [Bay()]));

        (await handler.HandleAsync(Query())).Value.Slots.ShouldBeEmpty();
    }

    [Fact]
    public async Task HandleAsync_BayOfTheWrongType_IsIgnored()
    {
        var handler = Handler(Store([Saigon()], technicians: [Tech()], bays: [Bay(type: BayType.Lift)]));

        (await handler.HandleAsync(Query())).Value.Slots.ShouldBeEmpty();
    }

    [Fact]
    public async Task HandleAsync_InactiveBay_IsIgnored()
    {
        var handler = Handler(Store([Saigon()], technicians: [Tech()], bays: [Bay(isActive: false)]));

        (await handler.HandleAsync(Query())).Value.Slots.ShouldBeEmpty();
    }

    [Fact]
    public async Task HandleAsync_NowInsideTheDay_HidesPastSlots()
    {
        var handler = Handler(
            Store([Saigon()], technicians: [Tech()], bays: [Bay()]),
            now: Utc(2027, 1, 12, 3, 0));

        var result = await handler.HandleAsync(Query());

        result.Value.Slots[0].StartUtc.ShouldBe(Utc(2027, 1, 12, 3, 15));
    }

    [Fact]
    public async Task HandleAsync_PastDate_ReturnsEmptySlots()
    {
        var handler = Handler(
            Store([Saigon()], technicians: [Tech()], bays: [Bay()]),
            now: Utc(2027, 1, 20, 0, 0));

        var result = await handler.HandleAsync(Query());

        result.IsSuccess.ShouldBeTrue();
        result.Value.Slots.ShouldBeEmpty();
    }

    [Fact]
    public async Task HandleAsync_InactiveDealership_ReturnsEmptySlots()
    {
        var handler = Handler(Store([Saigon(isActive: false)], technicians: [Tech()], bays: [Bay()]));

        var result = await handler.HandleAsync(Query());

        result.IsSuccess.ShouldBeTrue();
        result.Value.Slots.ShouldBeEmpty();
        result.Value.TimeZone.ShouldBe("Asia/Ho_Chi_Minh");
    }

    [Fact]
    public async Task HandleAsync_UnknownDealership_ReturnsDealershipNotFound()
    {
        var handler = Handler(Store([Saigon()], technicians: [Tech()], bays: [Bay()]));

        var result = await handler.HandleAsync(Query(Guid.NewGuid()));

        result.IsSuccess.ShouldBeFalse();
        result.Error.ShouldBe(AvailabilityErrors.DealershipNotFound);
    }

    [Fact]
    public async Task HandleAsync_UnknownServiceType_ReturnsServiceTypeNotFound()
    {
        var handler = Handler(Store([Saigon()], technicians: [Tech()], bays: [Bay()]));

        var result = await handler.HandleAsync(new GetAvailabilityQuery(SaigonId, Guid.NewGuid(), Day));

        result.IsSuccess.ShouldBeFalse();
        result.Error.ShouldBe(AvailabilityErrors.ServiceTypeNotFound);
    }

    private static DateTimeOffset Utc(int year, int month, int day, int hour, int minute) =>
        new(year, month, day, hour, minute, 0, TimeSpan.Zero);

    [Fact]
    public async Task HandleAsync_RecordsTheAvailabilityDurationOnceForEveryCallIncludingNotFound()
    {
        using var probe = new Keyloop.Scheduler.Api.Tests.Fixtures.TelemetryProbe();
        var store = Store([Saigon()]);
        var handler = Handler(store, telemetry: probe.Telemetry);

        await handler.HandleAsync(new GetAvailabilityQuery(SaigonId, ServiceTypeId, new DateOnly(2027, 1, 12)));
        await handler.HandleAsync(new GetAvailabilityQuery(Guid.NewGuid(), ServiceTypeId, new DateOnly(2027, 1, 12)));

        probe.Count("availability_duration_seconds").ShouldBe(2);
    }

    private static Dealership Kiritimati() => new(
        Guid.Parse("11111111-1111-1111-1111-111111111199"), "Kiritimati", "3 Street", "Pacific/Kiritimati",
        new TimeOnly(8, 0), new TimeOnly(17, 0), Created);

    [Fact]
    public async Task HandleAsync_DealershipFourteenHoursAheadOnTheBoundDay_OffersOnlyTheSlotsThatStartBeforeTheBound()
    {
        // 08:00 on 1 Jan 2100 in UTC+14 is 18:00 UTC on 31 Dec 2099: bookable, although the local date is the bound's date.
        var dealership = Kiritimati();
        var tech = new Technician(TechId, dealership.Id, "Tech", [SkillId]);
        var bay = new ServiceBay(BayId, dealership.Id, "Bay", BayType.General);
        var handler = Handler(Store([dealership], technicians: [tech], bays: [bay]));

        var result = await handler.HandleAsync(new GetAvailabilityQuery(dealership.Id, ServiceTypeId, new DateOnly(2100, 1, 1)));

        result.IsSuccess.ShouldBeTrue();
        result.Value.Slots.ShouldNotBeEmpty();
        result.Value.Slots.ShouldAllBe(s => s.StartUtc < new DateTimeOffset(2100, 1, 1, 0, 0, 0, TimeSpan.Zero));
    }

    [Theory]
    [InlineData(2100, 1, 2)]
    [InlineData(9999, 12, 31)]
    public async Task HandleAsync_LocalDateThatCannotBeBookedInAnyTimeZone_ReturnsNoSlotsWithoutSearching(int year, int month, int day)
    {
        var dealership = Kiritimati();
        var handler = Handler(Store([dealership], technicians: [new Technician(TechId, dealership.Id, "Tech", [SkillId])], bays: [new ServiceBay(BayId, dealership.Id, "Bay", BayType.General)]));

        var result = await handler.HandleAsync(new GetAvailabilityQuery(dealership.Id, ServiceTypeId, new DateOnly(year, month, day)));

        result.IsSuccess.ShouldBeTrue();
        result.Value.Slots.ShouldBeEmpty();
    }
}
