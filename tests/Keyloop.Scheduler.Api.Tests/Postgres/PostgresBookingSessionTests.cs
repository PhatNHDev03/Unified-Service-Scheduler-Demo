using Keyloop.Scheduler.Application.Abstractions.Booking;
using Keyloop.Scheduler.Application.Abstractions.Repositories;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Domain.ValueObjects;
using Keyloop.Scheduler.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Postgres;

[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class PostgresBookingSessionTests
{
    private static readonly Guid Saigon = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Customer1 = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Camry = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid CrV = Guid.Parse("33333333-3333-3333-3333-333333333334");
    private static readonly Guid OilChange = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid GeneralService = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid Tech1 = Guid.Parse("66666666-6666-6666-6666-666666666661");
    private static readonly Guid Tech2 = Guid.Parse("66666666-6666-6666-6666-666666666662");
    private static readonly Guid Tech3 = Guid.Parse("66666666-6666-6666-6666-666666666663");
    private static readonly Guid GeneralOnlyTech = Guid.Parse("66666666-6666-6666-6666-666666666667"); // spec 011: Saigon, General Service only
    private static readonly Guid Bay1 = Guid.Parse("77777777-7777-7777-7777-777777777701");
    private static readonly Guid Bay2 = Guid.Parse("77777777-7777-7777-7777-777777777702");
    private static readonly DateTimeOffset Now = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly PostgresFixture _postgres;

    public PostgresBookingSessionTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    private static TimeSlot Slot(int startHour, int startMinute, int endHour, int endMinute) =>
        new(Utc(startHour, startMinute), Utc(endHour, endMinute));

    private static DateTimeOffset Utc(int hour, int minute = 0) => new(2027, 1, 12, hour, minute, 0, TimeSpan.Zero);

    // Saigon's local day 12 Jan 2027 in UTC.
    private static readonly TimeSlot LocalDay = new(
        new DateTimeOffset(2027, 1, 11, 17, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2027, 1, 12, 17, 0, 0, TimeSpan.Zero));

    private static Appointment Booking(Guid technician, Guid bay, Guid vehicle, TimeSlot slot) =>
        new(Guid.NewGuid(), Saigon, Customer1, vehicle, OilChange, technician, bay, slot, AppointmentStatus.Confirmed, Now);

    private async Task<ServiceProvider> CreateProviderAsync()
    {
        var services = new ServiceCollection();
        services.AddSingleton<Keyloop.Scheduler.Application.Abstractions.IClock>(new Fixtures.FixedClock(Now));
        services.AddInfrastructure(await _postgres.CreateDatabaseAsync());
        return services.BuildServiceProvider();
    }

    private static async Task Commit(IBookingSessionFactory sessions, Appointment appointment)
    {
        await using var session = await sessions.BeginAsync();
        session.Add(appointment);
        await session.CommitAsync();
    }

    [Fact]
    public async Task ListFreeTechniciansAsync_ReturnsQualifiedFreeTechniciansWithTheirDailyLoad()
    {
        await using var provider = await CreateProviderAsync();
        var sessions = provider.GetRequiredService<IBookingSessionFactory>();
        await Commit(sessions, Booking(Tech1, Bay1, Camry, Slot(4, 0, 4, 30))); // Tech1: one job that local day
        await Commit(sessions, Booking(Tech2, Bay2, CrV, Slot(2, 0, 3, 0))); // Tech2: busy 02:00-03:00

        await using var session = await sessions.BeginAsync();
        var free = await session.ListFreeTechniciansAsync(Saigon, GeneralService, Slot(2, 0, 2, 30), LocalDay);

        // Tech2 is busy. Skills held: Tech1 and Tech3 two each, the General-only technician one (spec 011).
        free.Select(c => (c.TechnicianId, c.ConfirmedCountOnLocalDay, c.SkillCount))
            .ShouldBe([(Tech1, 1, 2), (Tech3, 0, 2), (GeneralOnlyTech, 0, 1)]);
    }

    [Fact]
    public async Task ListFreeTechniciansAsync_CountsOnTheLocalDayNotTheUtcDay()
    {
        await using var provider = await CreateProviderAsync();
        var sessions = provider.GetRequiredService<IBookingSessionFactory>();
        // 18:00Z on 11 Jan is 01:00 on 12 Jan in Saigon: inside the local day.
        await Commit(sessions, Booking(Tech1, Bay1, Camry, new TimeSlot(
            new DateTimeOffset(2027, 1, 11, 18, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2027, 1, 11, 18, 30, 0, TimeSpan.Zero))));

        await using var session = await sessions.BeginAsync();
        var free = await session.ListFreeTechniciansAsync(Saigon, GeneralService, Slot(2, 0, 2, 30), LocalDay);

        free.Single(c => c.TechnicianId == Tech1).ConfirmedCountOnLocalDay.ShouldBe(1);
    }

    [Fact]
    public async Task ListFreeBayIdsAsync_SkipsBusyBaysAndKeepsIdOrder()
    {
        await using var provider = await CreateProviderAsync();
        var sessions = provider.GetRequiredService<IBookingSessionFactory>();
        await Commit(sessions, Booking(Tech1, Bay1, Camry, Slot(2, 0, 3, 0)));

        await using var session = await sessions.BeginAsync();

        (await session.ListFreeBayIdsAsync(Saigon, BayType.General, Slot(2, 30, 3, 30))).ShouldBe([Bay2]);
        (await session.ListFreeBayIdsAsync(Saigon, BayType.General, Slot(3, 0, 4, 0))).ShouldBe([Bay1, Bay2]);
    }

    [Fact]
    public async Task IsVehicleBusyAsync_DetectsOverlapButNotAdjacency()
    {
        await using var provider = await CreateProviderAsync();
        var sessions = provider.GetRequiredService<IBookingSessionFactory>();
        await Commit(sessions, Booking(Tech1, Bay1, Camry, Slot(2, 0, 3, 0)));

        await using var session = await sessions.BeginAsync();

        (await session.IsVehicleBusyAsync(Camry, Slot(2, 30, 3, 30))).ShouldBeTrue();
        (await session.IsVehicleBusyAsync(Camry, Slot(3, 0, 4, 0))).ShouldBeFalse();
        (await session.IsVehicleBusyAsync(CrV, Slot(2, 30, 3, 30))).ShouldBeFalse();
    }

    [Theory]
    [InlineData("technician")]
    [InlineData("bay")]
    [InlineData("vehicle")]
    public async Task CommitAsync_LosingTheRace_ThrowsBookingConflictWithTheViolatedConstraint(string shared)
    {
        await using var provider = await CreateProviderAsync();
        var sessions = provider.GetRequiredService<IBookingSessionFactory>();

        // Two requests both looked, both saw the slot free, both tried to insert; the second one loses.
        await using var winner = await sessions.BeginAsync();
        await using var loser = await sessions.BeginAsync();
        winner.Add(Booking(Tech1, Bay1, Camry, Slot(2, 0, 3, 0)));
        loser.Add(Booking(
            shared == "technician" ? Tech1 : Tech2,
            shared == "bay" ? Bay1 : Bay2,
            shared == "vehicle" ? Camry : CrV,
            Slot(2, 30, 3, 30)));

        await winner.CommitAsync();
        var thrown = await Should.ThrowAsync<BookingConflictException>(() => loser.CommitAsync());

        thrown.Constraint.ShouldBe(shared switch
        {
            "technician" => BookingConstraints.Technician,
            "bay" => BookingConstraints.Bay,
            _ => BookingConstraints.Vehicle,
        });
        (await provider.GetRequiredService<IAppointmentRepository>().ListAllAsync()).Count.ShouldBe(1);
    }

    [Fact]
    public async Task DisposeWithoutCommit_RollsBackTheInsert()
    {
        await using var provider = await CreateProviderAsync();
        var sessions = provider.GetRequiredService<IBookingSessionFactory>();

        await using (var session = await sessions.BeginAsync())
        {
            session.Add(Booking(Tech1, Bay1, Camry, Slot(2, 0, 3, 0)));
            await session.DisposeAsync();
        }

        (await provider.GetRequiredService<IAppointmentRepository>().ListAllAsync()).ShouldBeEmpty();
    }

    /// <summary>
    /// Review finding P-2: two cancels that both read the appointment as <c>Confirmed</c>. Only the conditional
    /// <c>UPDATE ... WHERE status = 'Confirmed'</c> keeps the second one from rewriting when it was cancelled.
    /// </summary>
    [Fact]
    public async Task CancelAsync_ASecondCancelWithALaterTime_KeepsTheFirstCancelledAt()
    {
        await using var provider = await CreateProviderAsync();
        var sessions = provider.GetRequiredService<IBookingSessionFactory>();
        var appointment = Booking(Tech1, Bay1, Camry, Slot(2, 0, 3, 0));
        await Commit(sessions, appointment);
        var writer = provider.GetRequiredService<IAppointmentWriter>();
        var first = Now.AddHours(1);
        var second = Now.AddHours(2);

        await writer.CancelAsync(appointment.Cancel(first));
        await writer.CancelAsync(appointment.Cancel(second)); // built from the Confirmed copy, like a concurrent request

        var stored = await provider.GetRequiredService<IAppointmentRepository>().GetByIdAsync(appointment.Id);
        stored!.Status.ShouldBe(AppointmentStatus.Cancelled);
        stored.CancelledAtUtc.ShouldBe(first);
    }

    [Fact]
    public async Task ListConfirmedForVehicleOverlappingAsync_SeesTheVehicleAtAnyDealershipButNotAdjacentOrCancelledOnes()
    {
        var london = Guid.Parse("11111111-1111-1111-1111-111111111112");
        var londonTech = Guid.Parse("66666666-6666-6666-6666-666666666664");
        var londonBay = Guid.Parse("77777777-7777-7777-7777-777777777801");
        await using var provider = await CreateProviderAsync();
        var sessions = provider.GetRequiredService<IBookingSessionFactory>();
        var atLondon = new Appointment(Guid.NewGuid(), london, Customer1, Camry, OilChange, londonTech, londonBay, Slot(2, 0, 3, 0), AppointmentStatus.Confirmed, Now);
        var adjacent = Booking(Tech1, Bay1, Camry, Slot(3, 0, 4, 0));
        var cancelled = Booking(Tech2, Bay2, Camry, Slot(2, 0, 3, 0));
        // A Confirmed booking would collide with the next two: cancel it first, which is exactly what frees the vehicle.
        await Commit(sessions, cancelled);
        await provider.GetRequiredService<IAppointmentWriter>().CancelAsync(cancelled.Cancel(Now));
        await Commit(sessions, atLondon);
        await Commit(sessions, adjacent);
        var repository = provider.GetRequiredService<IAppointmentRepository>();

        var found = await repository.ListConfirmedForVehicleOverlappingAsync(Camry, Slot(2, 30, 3, 0));

        found.ShouldHaveSingleItem().Id.ShouldBe(atLondon.Id);
        (await repository.ListConfirmedForVehicleOverlappingAsync(CrV, Slot(2, 30, 3, 0))).ShouldBeEmpty();
    }

    [Fact]
    public async Task AppointmentRepository_RoundTripsADomainAppointmentAndFindsOverlaps()
    {
        await using var provider = await CreateProviderAsync();
        var sessions = provider.GetRequiredService<IBookingSessionFactory>();
        var appointment = Booking(Tech1, Bay1, Camry, Slot(2, 0, 3, 0));
        await Commit(sessions, appointment);
        var repository = provider.GetRequiredService<IAppointmentRepository>();

        var loaded = await repository.GetByIdAsync(appointment.Id);
        var overlapping = await repository.ListConfirmedOverlappingAsync(Saigon, Slot(1, 0, 10, 0));
        var adjacent = await repository.ListConfirmedOverlappingAsync(Saigon, Slot(3, 0, 4, 0));

        loaded.ShouldNotBeNull();
        loaded.Slot.ShouldBe(appointment.Slot);
        loaded.TechnicianId.ShouldBe(Tech1);
        loaded.Status.ShouldBe(AppointmentStatus.Confirmed);
        overlapping.ShouldHaveSingleItem().Id.ShouldBe(appointment.Id);
        adjacent.ShouldBeEmpty();
    }
}
