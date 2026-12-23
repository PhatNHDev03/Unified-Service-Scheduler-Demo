using Keyloop.Scheduler.Application.Abstractions.Booking;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Domain.ValueObjects;
using Keyloop.Scheduler.Infrastructure.Mock;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Infrastructure;

/// <summary>
/// Audit 001-4: the in-memory booking session must list only technicians and bays that belong to the dealership, are active,
/// qualify (skill / bay type) and are free of <c>Confirmed</c> appointments. Each test breaks exactly one of those rules,
/// so dropping one filter in the session turns exactly the matching test red.
/// </summary>
public sealed class InMemoryBookingSessionFilterTests
{
    private static readonly Guid Here = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Elsewhere = Guid.Parse("11111111-1111-1111-1111-111111111112");
    private static readonly Guid Skill = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid GoodTech = Guid.Parse("66666666-6666-6666-6666-666666666663");
    private static readonly Guid InactiveTech = Guid.Parse("66666666-6666-6666-6666-666666666661"); // lowest id on purpose
    private static readonly Guid ForeignTech = Guid.Parse("66666666-6666-6666-6666-666666666662");
    private static readonly Guid GoodBay = Guid.Parse("77777777-7777-7777-7777-777777777703");
    private static readonly Guid InactiveBay = Guid.Parse("77777777-7777-7777-7777-777777777701");
    private static readonly Guid ForeignBay = Guid.Parse("77777777-7777-7777-7777-777777777702");
    private static readonly Guid LiftBay = Guid.Parse("77777777-7777-7777-7777-777777777700");
    private static readonly DateTimeOffset Created = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset At(int hour, int minute = 0) => new(2027, 1, 12, hour, minute, 0, TimeSpan.Zero);

    private static readonly TimeSlot Slot = new(At(2), At(2, 30));
    private static readonly TimeSlot Day = new(At(0), At(23, 59));

    private static InMemorySchedulerStore Store(params Appointment[] appointments) =>
        new(
            [
                new Dealership(Here, "Here", "A", "UTC", new TimeOnly(8, 0), new TimeOnly(17, 0), Created),
                new Dealership(Elsewhere, "Elsewhere", "A", "UTC", new TimeOnly(8, 0), new TimeOnly(17, 0), Created),
            ],
            technicians:
            [
                new Technician(GoodTech, Here, "Good", [Skill]),
                new Technician(InactiveTech, Here, "Inactive", [Skill], isActive: false),
                new Technician(ForeignTech, Elsewhere, "Foreign", [Skill]),
            ],
            serviceBays:
            [
                new ServiceBay(GoodBay, Here, "Good", BayType.General),
                new ServiceBay(InactiveBay, Here, "Inactive", BayType.General, isActive: false),
                new ServiceBay(ForeignBay, Elsewhere, "Foreign", BayType.General),
                new ServiceBay(LiftBay, Here, "Lift", BayType.Lift),
            ],
            appointments: appointments);

    private static Appointment Booking(Guid technician, Guid bay, AppointmentStatus status = AppointmentStatus.Confirmed) =>
        new(Guid.NewGuid(), Here, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), technician, bay, Slot, status, Created,
            status == AppointmentStatus.Cancelled ? Created.AddDays(1) : null);

    private static async Task<IReadOnlyList<Guid>> FreeTechnicians(InMemorySchedulerStore store)
    {
        await using var session = new InMemoryBookingSession(store);
        return (await session.ListFreeTechniciansAsync(Here, Skill, Slot, Day)).Select(c => c.TechnicianId).ToList();
    }

    private static async Task<IReadOnlyList<Guid>> FreeBays(InMemorySchedulerStore store, BayType type = BayType.General)
    {
        await using var session = new InMemoryBookingSession(store);
        return await session.ListFreeBayIdsAsync(Here, type, Slot);
    }

    [Fact]
    public async Task ListFreeTechniciansAsync_TechnicianOfAnotherDealership_IsNeverListed()
    {
        (await FreeTechnicians(Store())).ShouldNotContain(ForeignTech);
    }

    [Fact]
    public async Task ListFreeTechniciansAsync_InactiveTechnician_IsNeverListed()
    {
        (await FreeTechnicians(Store())).ShouldNotContain(InactiveTech);
    }

    [Fact]
    public async Task ListFreeTechniciansAsync_OnlyTheActiveQualifiedTechnicianOfTheDealership_IsListed()
    {
        (await FreeTechnicians(Store())).ShouldBe([GoodTech]);
    }

    [Fact]
    public async Task ListFreeTechniciansAsync_CancelledAppointment_DoesNotMakeTheTechnicianBusy()
    {
        var store = Store(Booking(GoodTech, GoodBay, AppointmentStatus.Cancelled));

        (await FreeTechnicians(store)).ShouldBe([GoodTech]);
    }

    [Fact]
    public async Task ListFreeTechniciansAsync_ConfirmedOverlappingAppointment_MakesTheTechnicianBusy()
    {
        var store = Store(Booking(GoodTech, GoodBay));

        (await FreeTechnicians(store)).ShouldBeEmpty();
    }

    [Fact]
    public async Task ListFreeBayIdsAsync_BayOfAnotherDealership_IsNeverListed()
    {
        (await FreeBays(Store())).ShouldNotContain(ForeignBay);
    }

    [Fact]
    public async Task ListFreeBayIdsAsync_InactiveBay_IsNeverListed()
    {
        (await FreeBays(Store())).ShouldNotContain(InactiveBay);
    }

    [Fact]
    public async Task ListFreeBayIdsAsync_BayOfAnotherType_IsNeverListed()
    {
        (await FreeBays(Store())).ShouldNotContain(LiftBay);
        (await FreeBays(Store(), BayType.Lift)).ShouldBe([LiftBay]);
    }

    [Fact]
    public async Task ListFreeBayIdsAsync_OnlyTheActiveBayOfTheRightTypeAtTheDealership_IsListed()
    {
        (await FreeBays(Store())).ShouldBe([GoodBay]);
    }

    [Fact]
    public async Task ListFreeBayIdsAsync_CancelledAppointment_DoesNotMakeTheBayBusy()
    {
        var store = Store(Booking(GoodTech, GoodBay, AppointmentStatus.Cancelled));

        (await FreeBays(store)).ShouldBe([GoodBay]);
    }

    [Fact]
    public async Task ListFreeBayIdsAsync_ConfirmedOverlappingAppointment_MakesTheBayBusy()
    {
        var store = Store(Booking(GoodTech, GoodBay));

        (await FreeBays(store)).ShouldBeEmpty();
    }
}
