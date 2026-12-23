using Keyloop.Scheduler.Api.Tests.Fixtures;
using Keyloop.Scheduler.Application.Abstractions.Booking;
using Keyloop.Scheduler.Application.Appointments;
using Keyloop.Scheduler.Application.Telemetry;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Domain.ValueObjects;
using Keyloop.Scheduler.Infrastructure.Mock;
using Shouldly;
using static Keyloop.Scheduler.Api.Tests.Fixtures.BookingWorld;

namespace Keyloop.Scheduler.Api.Tests.Application.Appointments;

/// <summary>
/// Audit 001-3: the <c>409 booking_contention</c> that follows three lost races carries <c>suggestedSlots</c>
/// (up to 3, all free), like <c>no_resources_available</c> does.
/// </summary>
public sealed class BookAppointmentSuggestionsAfterContentionTests
{
    private static readonly Guid Tech3 = Guid.Parse("66666666-6666-6666-6666-666666666663");
    private static readonly Guid Bay3 = Guid.Parse("77777777-7777-7777-7777-777777777703");

    private static SchedulerTelemetry Telemetry() =>
        new(new System.Diagnostics.Metrics.Meter("unused"), new System.Diagnostics.ActivitySource("unused"));

    private static Appointment Busy(Guid technician, Guid bay, DateTimeOffset start, int minutes) =>
        new(Guid.NewGuid(), SaigonId, Customer2, Guid.NewGuid(), OilChange, technician, bay,
            new TimeSlot(start, start.AddMinutes(minutes)), AppointmentStatus.Confirmed, Created);

    private static InMemorySchedulerStore StoreWithThreeOfEach(IEnumerable<Appointment>? appointments = null) =>
        new(
            [new Dealership(SaigonId, "Saigon", "1 Street", "Asia/Ho_Chi_Minh", new TimeOnly(8, 0), new TimeOnly(17, 0), Created)],
            [new ServiceType(OilChange, "Oil Change", 30, SkillId, BayType.General)],
            [new Vehicle(Camry, Customer1, "KLTEST00000000001", "Toyota", "Camry", 2021)],
            [new Technician(Tech1, SaigonId, "T1", [SkillId]), new Technician(Tech2, SaigonId, "T2", [SkillId]), new Technician(Tech3, SaigonId, "T3", [SkillId])],
            [new ServiceBay(Bay1, SaigonId, "B1", BayType.General), new ServiceBay(Bay2, SaigonId, "B2", BayType.General), new ServiceBay(Bay3, SaigonId, "B3", BayType.General)],
            appointments,
            [new Customer(Customer1, "Mai", "m@example.com", "1"), new Customer(Customer2, "Hung", "h@example.com", "2")]);

    [Fact]
    public async Task HandleAsync_ThreeRacesLostToRealRivals_ReturnsContentionWithThreeFreeSuggestionsAwayFromTheTakenSlot()
    {
        // Three rivals each take the technician and bay this request chose, so after attempt 3 the whole slot is busy.
        var store = StoreWithThreeOfEach();
        var sessions = new LosingRaceBookingSessionFactory(
            new InMemoryBookingSessionFactory(store), store, losses: 3, BookingConstraints.Technician, rivalTakesResources: true);

        var result = await Handler(store, Telemetry(), sessions).HandleAsync(Command());

        var conflict = result.Error.ShouldBeOfType<SlotConflictError>();
        conflict.Code.ShouldBe("booking_contention");
        sessions.SessionsBegun.ShouldBe(3);
        var taken = new TimeSlot(NineAm, NineAm.AddMinutes(30));
        conflict.SuggestedSlots.Count.ShouldBe(3); // at most three, and here exactly three exist
        conflict.SuggestedSlots.ShouldAllBe(s => !new TimeSlot(s.StartUtc, s.EndUtc).Overlaps(taken)); // free: not the taken slot
        conflict.SuggestedSlots.Select(s => s.StartUtc).ShouldBe([NineAm.AddMinutes(-30), NineAm.AddMinutes(30), NineAm.AddMinutes(-45)]);
    }

    [Fact]
    public async Task HandleAsync_ThreeRacesLostButNothingWasTaken_SuggestionsAreFreeAndMayStartWithTheRequestedTime()
    {
        // ACCEPTED BEHAVIOUR (spec 001): when the lost races left the slot free again (a deadlock victim, a rival that
        // rolled back or cancelled), the requested start itself is the nearest free slot and is suggested first. It is free
        // right now, so it is a correct suggestion. Both technicians and bays are busy 09:30-10:30 local, so only the
        // times that end by 09:30 or start from 10:30 are free besides the requested 09:00.
        var busyStart = NineAm.AddMinutes(30);
        var store = Store([Busy(Tech1, Bay1, busyStart, 60), Busy(Tech2, Bay2, busyStart, 60)]);
        var sessions = new LosingRaceBookingSessionFactory(new InMemoryBookingSessionFactory(store), store, losses: 3, constraint: null);

        var result = await Handler(store, Telemetry(), sessions).HandleAsync(Command());

        var conflict = result.Error.ShouldBeOfType<SlotConflictError>();
        conflict.Code.ShouldBe("booking_contention");
        conflict.SuggestedSlots.Count.ShouldBeGreaterThan(0);
        conflict.SuggestedSlots.Count.ShouldBeLessThanOrEqualTo(3);
        var busy = new TimeSlot(busyStart, busyStart.AddMinutes(60));
        conflict.SuggestedSlots.ShouldAllBe(s => !new TimeSlot(s.StartUtc, s.EndUtc).Overlaps(busy));
        conflict.SuggestedSlots[0].StartUtc.ShouldBe(NineAm); // the requested start, free again
        conflict.SuggestedSlots.Select(s => s.StartUtc).ShouldBe([NineAm, NineAm.AddMinutes(-15), NineAm.AddMinutes(-30)]);
        store.SnapshotAppointments().Count.ShouldBe(2); // nothing was booked by the three lost attempts
    }
}
