using Keyloop.Scheduler.Application.Telemetry;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Infrastructure.Mock;
using Shouldly;
using static Keyloop.Scheduler.Api.Tests.Fixtures.BookingWorld;

namespace Keyloop.Scheduler.Api.Tests.Application.Appointments;

/// <summary>
/// Audit 001-4: whatever the handler books must belong to the booking's dealership, be active, and be of the right kind,
/// even when decoys with LOWER ids (the ones the "lowest id" rule would pick first) sit around the right resources.
/// </summary>
public sealed class BookAppointmentResourceChoiceTests
{
    private static readonly Guid OtherDealership = Guid.Parse("11111111-1111-1111-1111-111111111112");
    private static readonly Guid OtherSkill = Guid.Parse("55555555-5555-5555-5555-555555555556");

    // Decoys all sort before the right resources (…0 and …1 < …5), so a missing filter would pick one of them.
    private static readonly Guid InactiveTech = Guid.Parse("66666666-6666-6666-6666-666666666650");
    private static readonly Guid ForeignTech = Guid.Parse("66666666-6666-6666-6666-666666666651");
    private static readonly Guid UnskilledTech = Guid.Parse("66666666-6666-6666-6666-666666666652");
    private static readonly Guid RightTech = Guid.Parse("66666666-6666-6666-6666-666666666659");
    private static readonly Guid LiftBay = Guid.Parse("77777777-7777-7777-7777-777777777750");
    private static readonly Guid InactiveBay = Guid.Parse("77777777-7777-7777-7777-777777777751");
    private static readonly Guid ForeignBay = Guid.Parse("77777777-7777-7777-7777-777777777752");
    private static readonly Guid RightBay = Guid.Parse("77777777-7777-7777-7777-777777777759");

    private static InMemorySchedulerStore StoreWithDecoys() =>
        new(
            [
                new Dealership(SaigonId, "Saigon", "1 Street", "Asia/Ho_Chi_Minh", new TimeOnly(8, 0), new TimeOnly(17, 0), Created),
                new Dealership(OtherDealership, "Other", "2 Street", "Asia/Ho_Chi_Minh", new TimeOnly(8, 0), new TimeOnly(17, 0), Created),
            ],
            [new ServiceType(OilChange, "Oil Change", 30, SkillId, BayType.General)],
            [new Vehicle(Camry, Customer1, "KLTEST00000000001", "Toyota", "Camry", 2021)],
            [
                new Technician(InactiveTech, SaigonId, "Inactive", [SkillId], isActive: false),
                new Technician(ForeignTech, OtherDealership, "Foreign", [SkillId]),
                new Technician(UnskilledTech, SaigonId, "Unskilled", [OtherSkill]),
                new Technician(RightTech, SaigonId, "Right", [SkillId]),
            ],
            [
                new ServiceBay(LiftBay, SaigonId, "Lift", BayType.Lift),
                new ServiceBay(InactiveBay, SaigonId, "Inactive", BayType.General, isActive: false),
                new ServiceBay(ForeignBay, OtherDealership, "Foreign", BayType.General),
                new ServiceBay(RightBay, SaigonId, "Right", BayType.General),
            ],
            customers: [new Customer(Customer1, "Mai", "m@example.com", "1")]);

    private static SchedulerTelemetry Telemetry() =>
        new(new System.Diagnostics.Metrics.Meter("unused"), new System.Diagnostics.ActivitySource("unused"));

    [Fact]
    public async Task HandleAsync_DecoysWithLowerIdsAround_BooksTheActiveQualifiedTechnicianOfTheDealership()
    {
        var store = StoreWithDecoys();

        var result = await Handler(store, Telemetry()).HandleAsync(Command());

        result.IsSuccess.ShouldBeTrue();
        result.Value.TechnicianId.ShouldBe(RightTech);
        var technician = store.SnapshotTechnicians().Single(t => t.Id == result.Value.TechnicianId);
        technician.DealershipId.ShouldBe(SaigonId);
        technician.IsActive.ShouldBeTrue();
        technician.HasSkill(SkillId).ShouldBeTrue();
    }

    [Fact]
    public async Task HandleAsync_DecoysWithLowerIdsAround_BooksTheActiveBayOfTheRightTypeAtTheDealership()
    {
        var store = StoreWithDecoys();

        var result = await Handler(store, Telemetry()).HandleAsync(Command());

        result.IsSuccess.ShouldBeTrue();
        result.Value.ServiceBayId.ShouldBe(RightBay);
        var bay = store.SnapshotServiceBays().Single(b => b.Id == result.Value.ServiceBayId);
        bay.DealershipId.ShouldBe(SaigonId);
        bay.IsActive.ShouldBeTrue();
        bay.BayType.ShouldBe(BayType.General);
        store.SnapshotAppointments().ShouldHaveSingleItem().ServiceBayId.ShouldBe(RightBay);
    }

    private static InMemorySchedulerStore StoreWith(IEnumerable<Technician> technicians, IEnumerable<ServiceBay> bays) =>
        new(
            [
                new Dealership(SaigonId, "Saigon", "1 Street", "Asia/Ho_Chi_Minh", new TimeOnly(8, 0), new TimeOnly(17, 0), Created),
                new Dealership(OtherDealership, "Other", "2 Street", "Asia/Ho_Chi_Minh", new TimeOnly(8, 0), new TimeOnly(17, 0), Created),
            ],
            [new ServiceType(OilChange, "Oil Change", 30, SkillId, BayType.General)],
            [new Vehicle(Camry, Customer1, "KLTEST00000000001", "Toyota", "Camry", 2021)],
            technicians,
            bays,
            customers: [new Customer(Customer1, "Mai", "m@example.com", "1")]);

    [Fact]
    public async Task HandleAsync_OnlyDecoyTechniciansExist_Returns409InsteadOfBookingAWrongTechnician()
    {
        var store = StoreWith(
            [
                new Technician(InactiveTech, SaigonId, "Inactive", [SkillId], isActive: false),
                new Technician(ForeignTech, OtherDealership, "Foreign", [SkillId]),
                new Technician(UnskilledTech, SaigonId, "Unskilled", [OtherSkill]),
            ],
            [new ServiceBay(RightBay, SaigonId, "Right", BayType.General)]);

        var result = await Handler(store, Telemetry()).HandleAsync(Command());

        result.Error!.Code.ShouldBe("no_resources_available");
        store.SnapshotAppointments().ShouldBeEmpty();
    }

    [Fact]
    public async Task HandleAsync_OnlyDecoyBaysExist_Returns409InsteadOfBookingAWrongBay()
    {
        var store = StoreWith(
            [new Technician(RightTech, SaigonId, "Right", [SkillId])],
            [
                new ServiceBay(LiftBay, SaigonId, "Lift", BayType.Lift),
                new ServiceBay(InactiveBay, SaigonId, "Inactive", BayType.General, isActive: false),
                new ServiceBay(ForeignBay, OtherDealership, "Foreign", BayType.General),
            ]);

        var result = await Handler(store, Telemetry()).HandleAsync(Command());

        result.Error!.Code.ShouldBe("no_resources_available");
        store.SnapshotAppointments().ShouldBeEmpty();
    }
}
