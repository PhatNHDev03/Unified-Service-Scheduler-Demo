using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;

namespace Keyloop.Scheduler.Infrastructure.Mock;

/// <summary>
/// Deterministic demo data (spec 008). UUIDs use a repeated-digit pattern per kind so they can be typed into
/// Swagger / <c>Keyloop.Scheduler.Api.http</c>: 1111 dealerships, 2222 customers, 3333 vehicles, 4444 service types,
/// 5555 skills, 6666 technicians, 7777 service bays. Technicians: ...661-663 Saigon specialists, ...664-666 London specialists,
/// ...667 Saigon General-only, ...668 London General-only.
/// </summary>
public static class MockSeedData
{
    public static readonly DateTimeOffset SeedTimestampUtc = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private const string SeedActor = "system-seed";

    private static readonly Guid Saigon = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid London = Guid.Parse("11111111-1111-1111-1111-111111111112");

    private static readonly Guid GeneralService = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid BrakeSuspension = Guid.Parse("55555555-5555-5555-5555-555555555556");
    private static readonly Guid WheelAlignment = Guid.Parse("55555555-5555-5555-5555-555555555557");
    private static readonly Guid EvSystems = Guid.Parse("55555555-5555-5555-5555-555555555558");

    private static readonly Guid Customer1 = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Customer2 = Guid.Parse("22222222-2222-2222-2222-222222222223");

    public static IReadOnlyList<Dealership> CreateDealerships() =>
    [
        new Dealership(
            Saigon,
            "Saigon Central Motors",
            "123 Le Loi, District 1, Ho Chi Minh City, Vietnam",
            "Asia/Ho_Chi_Minh",
            new TimeOnly(8, 0),
            new TimeOnly(17, 0),
            SeedTimestampUtc,
            isActive: true,
            createdBy: SeedActor,
            updatedBy: SeedActor),
        new Dealership(
            London,
            "London West Auto",
            "45 Chiswick High Road, London W4 2EF, United Kingdom",
            "Europe/London",
            new TimeOnly(8, 30),
            new TimeOnly(17, 30),
            SeedTimestampUtc,
            isActive: true,
            createdBy: SeedActor,
            updatedBy: SeedActor),
    ];

    public static IReadOnlyList<Skill> CreateSkills() =>
    [
        new Skill(GeneralService, "General Service"),
        new Skill(BrakeSuspension, "Brake & Suspension"),
        new Skill(WheelAlignment, "Wheel Alignment"),
        new Skill(EvSystems, "EV Systems"),
    ];

    public static IReadOnlyList<ServiceType> CreateServiceTypes() =>
    [
        new ServiceType(Guid.Parse("44444444-4444-4444-4444-444444444444"), "Oil Change", 30, GeneralService, BayType.General),
        new ServiceType(Guid.Parse("44444444-4444-4444-4444-444444444445"), "Brake Service", 90, BrakeSuspension, BayType.Lift),
        new ServiceType(Guid.Parse("44444444-4444-4444-4444-444444444446"), "Wheel Alignment", 60, WheelAlignment, BayType.Alignment),
        new ServiceType(Guid.Parse("44444444-4444-4444-4444-444444444447"), "EV Battery Check", 60, EvSystems, BayType.EV),
    ];

    // Each dealership has four technicians (spec 011):
    //   - three specialists, ids ...661..663 (Saigon) and ...664..666 (London): General Service plus one specialty each
    //     (Brake, Alignment, EV), so every one of them holds exactly two skills;
    //   - one General-only technician, id ...667 (Saigon) and ...668 (London): General Service only, one skill.
    // The selection rule prefers the technician with fewer skills, so the General-only technician takes General work
    // (e.g. Oil Change) first and the specialists stay free for their specialty. The pre-existing ids never change.
    public static IReadOnlyList<Technician> CreateTechnicians() =>
    [
        new Technician(Guid.Parse("66666666-6666-6666-6666-666666666661"), Saigon, "Nguyen Van An", [GeneralService, BrakeSuspension]),
        new Technician(Guid.Parse("66666666-6666-6666-6666-666666666662"), Saigon, "Tran Minh Khoa", [GeneralService, WheelAlignment]),
        new Technician(Guid.Parse("66666666-6666-6666-6666-666666666663"), Saigon, "Le Thu Ha", [GeneralService, EvSystems]),
        new Technician(Guid.Parse("66666666-6666-6666-6666-666666666664"), London, "James Carter", [GeneralService, BrakeSuspension]),
        new Technician(Guid.Parse("66666666-6666-6666-6666-666666666665"), London, "Olivia Reed", [GeneralService, WheelAlignment]),
        new Technician(Guid.Parse("66666666-6666-6666-6666-666666666666"), London, "Daniel Hughes", [GeneralService, EvSystems]),
        new Technician(Guid.Parse("66666666-6666-6666-6666-666666666667"), Saigon, "Pham Quoc Bao", [GeneralService]),
        new Technician(Guid.Parse("66666666-6666-6666-6666-666666666668"), London, "Emma Clarke", [GeneralService]),
    ];

    // Each dealership: 2 General, 1 Lift, 1 Alignment, 1 EV bay.
    public static IReadOnlyList<ServiceBay> CreateServiceBays() =>
    [
        .. BaysFor(Saigon, "7777777777"),
        .. BaysFor(London, "7777777778"),
    ];

    public static IReadOnlyList<Customer> CreateCustomers() =>
    [
        new Customer(Customer1, "Tran Thi Mai", "mai.tran@example.com", "+84 90 000 0001"),
        new Customer(Customer2, "Le Van Hung", "hung.le@example.com", "+84 90 000 0002"),
    ];

    public static IReadOnlyList<Vehicle> CreateVehicles() =>
    [
        new Vehicle(Guid.Parse("33333333-3333-3333-3333-333333333333"), Customer1, "KLTEST00000000001", "Toyota", "Camry", 2021),
        new Vehicle(Guid.Parse("33333333-3333-3333-3333-333333333334"), Customer1, "KLTEST00000000002", "Honda", "CR-V", 2019),
        new Vehicle(Guid.Parse("33333333-3333-3333-3333-333333333335"), Customer2, "KLTEST00000000003", "VinFast", "VF 8", 2023),
    ];

    // idPrefix is the first 10 hex digits of the last UUID group; the last 2 digits number the bay (01..05).
    private static IEnumerable<ServiceBay> BaysFor(Guid dealershipId, string idPrefix)
    {
        (string Name, BayType Type)[] layout =
        [
            ("General Bay 1", BayType.General),
            ("General Bay 2", BayType.General),
            ("Lift Bay", BayType.Lift),
            ("Alignment Bay", BayType.Alignment),
            ("EV Bay", BayType.EV),
        ];

        return layout.Select((bay, index) => new ServiceBay(
            Guid.Parse($"77777777-7777-7777-7777-{idPrefix}{index + 1:00}"),
            dealershipId,
            bay.Name,
            bay.Type));
    }
}
