using Keyloop.Scheduler.Api.Tests.Fixtures;
using Keyloop.Scheduler.Application.Abstractions.Booking;
using Keyloop.Scheduler.Application.Appointments;
using Keyloop.Scheduler.Application.Availability;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Domain.Services;
using Keyloop.Scheduler.Domain.ValueObjects;
using Keyloop.Scheduler.Infrastructure.Mock;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Application.Appointments;

/// <summary>Spec 005. Same one-dealership world as the booking tests: 2 technicians, 2 General bays, 30-minute Oil Change.</summary>
public sealed class BookAppointmentIdempotencyTests
{
    private static readonly Guid SaigonId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Customer1 = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Customer2 = Guid.Parse("22222222-2222-2222-2222-222222222223");
    private static readonly Guid Camry = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid CrV = Guid.Parse("33333333-3333-3333-3333-333333333334");
    private static readonly Guid Vf8 = Guid.Parse("33333333-3333-3333-3333-333333333335");
    private static readonly Guid OilChange = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid SkillId = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid Tech1 = Guid.Parse("66666666-6666-6666-6666-666666666661");
    private static readonly Guid Tech2 = Guid.Parse("66666666-6666-6666-6666-666666666662");
    private static readonly Guid Bay1 = Guid.Parse("77777777-7777-7777-7777-777777777701");
    private static readonly Guid Bay2 = Guid.Parse("77777777-7777-7777-7777-777777777702");
    private static readonly Guid Brake = Guid.Parse("44444444-4444-4444-4444-444444444445");
    private static readonly Guid BrakeSkill = Guid.Parse("55555555-5555-5555-5555-555555555556");
    private static readonly Guid BrakeTech = Guid.Parse("66666666-6666-6666-6666-666666666663");
    private static readonly DateTimeOffset Created = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset NineAm = new(2027, 1, 12, 2, 0, 0, TimeSpan.Zero);

    // Brake is a 30-minute General-bay service that only BrakeTech can do: one technician, so any rival makes it "none free".
    private static InMemorySchedulerStore Store(IEnumerable<Appointment>? appointments = null) =>
        new(
            [new Dealership(SaigonId, "Saigon", "1 Street", "Asia/Ho_Chi_Minh", new TimeOnly(8, 0), new TimeOnly(17, 0), Created)],
            [new ServiceType(OilChange, "Oil Change", 30, SkillId, BayType.General), new ServiceType(Brake, "Brake", 30, BrakeSkill, BayType.General)],
            [
                new Vehicle(Camry, Customer1, "KLTEST00000000001", "Toyota", "Camry", 2021),
                new Vehicle(CrV, Customer1, "KLTEST00000000002", "Honda", "CR-V", 2019),
                new Vehicle(Vf8, Customer2, "KLTEST00000000003", "VinFast", "VF 8", 2023),
            ],
            [new Technician(Tech1, SaigonId, "T1", [SkillId]), new Technician(Tech2, SaigonId, "T2", [SkillId]), new Technician(BrakeTech, SaigonId, "T3", [BrakeSkill])],
            [new ServiceBay(Bay1, SaigonId, "B1", BayType.General), new ServiceBay(Bay2, SaigonId, "B2", BayType.General)],
            appointments,
            [new Customer(Customer1, "Mai", "m@example.com", "1"), new Customer(Customer2, "Hung", "h@example.com", "2")]);

    private static BookAppointmentCommandHandler Handler(
        InMemorySchedulerStore store, DateTimeOffset? now = null, IBookingSessionFactory? sessions = null)
    {
        var clock = new FixedClock(now ?? Now);
        return new BookAppointmentCommandHandler(
            new InMemoryDealershipRepository(store),
            new InMemoryCustomerRepository(store),
            new InMemoryVehicleRepository(store),
            new InMemoryServiceTypeRepository(store),
            sessions ?? new InMemoryBookingSessionFactory(store),
            new AvailabilitySearcher(
                new InMemoryTechnicianRepository(store),
                new InMemoryServiceBayRepository(store),
                new InMemoryAppointmentRepository(store),
                clock),
            new SpecialistLastTechnicianSelectionStrategy(),
            clock,
            new Keyloop.Scheduler.Application.Telemetry.SchedulerTelemetry(new System.Diagnostics.Metrics.Meter("unused"), new System.Diagnostics.ActivitySource("unused")));
    }

    private static BookAppointmentCommand Command(
        string? key, Guid? customer = null, Guid? vehicle = null, DateTimeOffset? start = null, Guid? service = null) =>
        new(SaigonId, customer ?? Customer1, vehicle ?? Camry, service ?? OilChange, start ?? NineAm, key);

    [Fact]
    public async Task HandleAsync_FirstUseOfAKey_BooksOnce()
    {
        var store = Store();

        var result = await Handler(store).HandleAsync(Command("key-1"));

        result.IsSuccess.ShouldBeTrue();
        store.SnapshotAppointments().ShouldHaveSingleItem().Id.ShouldBe(result.Value.Id);
    }

    [Fact]
    public async Task HandleAsync_SameKeySamePayload_ReplaysTheStoredAppointmentWithoutBookingAgain()
    {
        var store = Store();
        var handler = Handler(store);
        var first = await handler.HandleAsync(Command("key-1"));

        var second = await handler.HandleAsync(Command("key-1"));

        second.IsSuccess.ShouldBeTrue();
        second.Value.ShouldBe(first.Value with { Replayed = true });
        store.SnapshotAppointments().Count.ShouldBe(1);
    }

    [Fact]
    public async Task HandleAsync_ReplayAfterTheAppointmentWasCancelled_ReturnsWhatWasAnsweredBefore()
    {
        var store = Store();
        var handler = Handler(store);
        var first = await handler.HandleAsync(Command("key-1"));
        store.TryCancelAppointment(store.SnapshotAppointments().Single().Cancel(Now.AddHours(1))).ShouldBeTrue();

        var second = await handler.HandleAsync(Command("key-1"));

        second.IsSuccess.ShouldBeTrue();
        second.Value.ShouldBe(first.Value with { Replayed = true });
        second.Value.Status.ShouldBe(AppointmentStatus.Confirmed);
    }

    [Theory]
    [InlineData("start")]
    [InlineData("vehicle")]
    public async Task HandleAsync_SameKeyDifferentPayload_ReturnsKeyReusedAndBooksNothingNew(string changed)
    {
        var store = Store();
        var handler = Handler(store);
        await handler.HandleAsync(Command("key-1"));

        var second = await handler.HandleAsync(changed == "start"
            ? Command("key-1", start: NineAm.AddMinutes(15))
            : Command("key-1", vehicle: CrV));

        second.Error.ShouldBe(BookingErrors.IdempotencyKeyReused);
        store.SnapshotAppointments().Count.ShouldBe(1);
    }

    [Fact]
    public async Task HandleAsync_SameKeyUsedByTwoCustomers_BooksBoth()
    {
        var store = Store();
        var handler = Handler(store);

        var first = await handler.HandleAsync(Command("shared", Customer1, Camry));
        var second = await handler.HandleAsync(Command("shared", Customer2, Vf8));

        first.IsSuccess.ShouldBeTrue();
        second.IsSuccess.ShouldBeTrue();
        second.Value.Id.ShouldNotBe(first.Value.Id);
        store.SnapshotAppointments().Count.ShouldBe(2);
    }

    [Fact]
    public async Task HandleAsync_RequestThatFailed_DoesNotConsumeTheKey()
    {
        var blockers = new[]
        {
            Existing(Tech1, Bay1, Guid.NewGuid()),
            Existing(Tech2, Bay2, Guid.NewGuid()),
        };
        var store = Store(blockers);
        var handler = Handler(store);
        (await handler.HandleAsync(Command("key-1"))).Error!.Code.ShouldBe("no_resources_available");
        foreach (var blocker in blockers)
        {
            store.TryCancelAppointment(blocker.Cancel(Now.AddHours(1)));
        }

        var retried = await handler.HandleAsync(Command("key-1"));

        retried.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task HandleAsync_ValidationFailure_DoesNotConsumeTheKey()
    {
        var store = Store();
        var handler = Handler(store);
        (await handler.HandleAsync(Command("key-1", start: NineAm.AddMinutes(10)))).Error.ShouldBe(BookingErrors.StartOffGrid);

        var corrected = await handler.HandleAsync(Command("key-1"));

        corrected.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task HandleAsync_LostRaceOnTheFirstAttempt_StillStoresTheKeyWhenTheRetryBooks()
    {
        var store = Store();
        var losing = new LosingRaceBookingSessionFactory(
            new InMemoryBookingSessionFactory(store), store, losses: 1, constraint: BookingConstraints.Technician);
        var handler = Handler(store, sessions: losing);

        var first = await handler.HandleAsync(Command("key-1"));
        var replay = await Handler(store).HandleAsync(Command("key-1"));

        first.IsSuccess.ShouldBeTrue();
        replay.Value.ShouldBe(first.Value with { Replayed = true });
        store.SnapshotAppointments().Count.ShouldBe(1);
    }

    [Fact]
    public async Task HandleAsync_KeyOlderThan24Hours_IsTreatedAsNew()
    {
        var store = Store();
        await Handler(store).HandleAsync(Command("key-1"));

        // 25 hours later the old key has expired, so a different payload with it is a fresh booking, not a 422.
        var later = await Handler(store, now: Now.AddHours(25)).HandleAsync(Command("key-1", vehicle: CrV));

        later.IsSuccess.ShouldBeTrue();
        store.SnapshotAppointments().Count.ShouldBe(2);
    }

    [Fact]
    public async Task HandleAsync_KeyYoungerThan24Hours_StillReplays()
    {
        var store = Store();
        var first = await Handler(store).HandleAsync(Command("key-1"));

        var later = await Handler(store, now: Now.AddHours(23)).HandleAsync(Command("key-1"));

        later.Value.ShouldBe(first.Value with { Replayed = true });
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" padded")]
    [InlineData("padded ")]
    public async Task HandleAsync_BlankOrPaddedKey_ReturnsInvalidKey(string key)
    {
        var store = Store();

        var result = await Handler(store).HandleAsync(Command(key));

        result.Error.ShouldBe(BookingErrors.InvalidIdempotencyKey);
        store.SnapshotAppointments().ShouldBeEmpty();
    }

    [Fact]
    public async Task HandleAsync_KeyOf129Characters_ReturnsInvalidKeyAnd128IsAccepted()
    {
        var store = Store();
        var handler = Handler(store);

        (await handler.HandleAsync(Command(new string('k', 129)))).Error.ShouldBe(BookingErrors.InvalidIdempotencyKey);
        (await handler.HandleAsync(Command(new string('k', 128)))).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task HandleAsync_NoKey_BehavesAsBefore()
    {
        var store = Store();
        var handler = Handler(store);

        var first = await handler.HandleAsync(Command(null));
        var other = await handler.HandleAsync(Command(null, vehicle: CrV));

        first.IsSuccess.ShouldBeTrue();
        other.IsSuccess.ShouldBeTrue();
        other.Value.Id.ShouldNotBe(first.Value.Id);
    }

    [Fact]
    public async Task HandleAsync_SixteenIdenticalRequestsInParallel_BookOnceAndAllReturnTheSameAppointment()
    {
        var store = Store();

        var results = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ =>
            Task.Run(() => Handler(store).HandleAsync(Command("parallel-key")))));

        results.ShouldAllBe(r => r.IsSuccess);
        results.Select(r => r.Value.Id).Distinct().Count().ShouldBe(1);
        store.SnapshotAppointments().Count.ShouldBe(1);
    }

    [Fact]
    public async Task HandleAsync_DuplicateCommitsBetweenTheClaimAndTheVehicleCheck_ReplaysInsteadOfVehicleAlreadyBooked()
    {
        var store = Store();
        AppointmentDto? rivalAnswer = null;
        var scripted = new ScriptedBookingSessionFactory(new InMemoryBookingSessionFactory(store));
        scripted.Before = async (operation, _) =>
        {
            // Our claim found nothing; now the duplicate request runs to the end, before we look at the vehicle.
            if (operation == ScriptedBookingSessionFactory.Operations.Vehicle && rivalAnswer is null)
            {
                rivalAnswer = (await Handler(store).HandleAsync(Command("key-1"))).Value;
            }
        };

        var result = await Handler(store, sessions: scripted).HandleAsync(Command("key-1"));

        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBe(rivalAnswer! with { Replayed = true });
        store.SnapshotAppointments().Count.ShouldBe(1);
    }

    [Fact]
    public async Task HandleAsync_DifferentPayloadCommitsBetweenTheClaimAndTheVehicleCheck_ReturnsKeyReused()
    {
        var store = Store();
        var scripted = new ScriptedBookingSessionFactory(new InMemoryBookingSessionFactory(store));
        var done = false;
        scripted.Before = async (operation, _) =>
        {
            if (operation == ScriptedBookingSessionFactory.Operations.Vehicle && !done)
            {
                done = true;
                // Same key, same vehicle, but a different start: books fine for the rival, and is a different payload for us.
                await Handler(store).HandleAsync(Command("key-1", start: NineAm.AddMinutes(15)));
            }
        };

        var result = await Handler(store, sessions: scripted).HandleAsync(Command("key-1"));

        result.Error.ShouldBe(BookingErrors.IdempotencyKeyReused);
    }

    [Fact]
    public async Task HandleAsync_VehicleBusyWithoutAKey_DoesNotRecheckAnything()
    {
        var store = Store();
        await Handler(store).HandleAsync(Command(null));
        var rechecks = 0;
        var scripted = new ScriptedBookingSessionFactory(new InMemoryBookingSessionFactory(store))
        {
            Before = (operation, _) =>
            {
                rechecks += operation == ScriptedBookingSessionFactory.Operations.Recheck ? 1 : 0;
                return Task.CompletedTask;
            },
        };

        var result = await Handler(store, sessions: scripted).HandleAsync(Command(null, start: NineAm.AddMinutes(15)));

        result.Error.ShouldBe(BookingErrors.VehicleAlreadyBooked);
        rechecks.ShouldBe(0);
    }

    [Fact]
    public async Task HandleAsync_VehicleBusyWithAKeyNobodyElseUsed_StillReturnsVehicleAlreadyBooked()
    {
        var store = Store();
        await Handler(store).HandleAsync(Command(null));

        var result = await Handler(store).HandleAsync(Command("fresh-key", start: NineAm.AddMinutes(15)));

        result.Error.ShouldBe(BookingErrors.VehicleAlreadyBooked);
    }

    [Fact]
    public async Task HandleAsync_DuplicateCommitsBetweenTheVehicleCheckAndTheTechnicianListing_ReplaysInsteadOfNoResources()
    {
        var store = Store();
        AppointmentDto? rivalAnswer = null;
        var scripted = new ScriptedBookingSessionFactory(new InMemoryBookingSessionFactory(store));
        scripted.Before = async (operation, _) =>
        {
            // The vehicle looked free; now the duplicate runs to the end and takes the only brake technician.
            if (operation == ScriptedBookingSessionFactory.Operations.Technicians && rivalAnswer is null)
            {
                rivalAnswer = (await Handler(store).HandleAsync(Command("key-1", service: Brake))).Value;
            }
        };

        var result = await Handler(store, sessions: scripted).HandleAsync(Command("key-1", service: Brake));

        result.IsSuccess.ShouldBeTrue();
        result.Value.Id.ShouldBe(rivalAnswer!.Id);
        result.Value.Replayed.ShouldBeTrue();
        store.SnapshotAppointments().Count.ShouldBe(1);
    }

    [Fact]
    public async Task HandleAsync_DifferentPayloadCommitsBetweenTheVehicleCheckAndTheTechnicianListing_ReturnsKeyReused()
    {
        var store = Store();
        var done = false;
        var scripted = new ScriptedBookingSessionFactory(new InMemoryBookingSessionFactory(store));
        scripted.Before = async (operation, _) =>
        {
            if (operation == ScriptedBookingSessionFactory.Operations.Technicians && !done)
            {
                done = true;
                // Same key, a start 15 minutes later: it overlaps ours, takes the only brake technician, and is another payload.
                (await Handler(store).HandleAsync(Command("key-1", start: NineAm.AddMinutes(15), service: Brake))).IsSuccess.ShouldBeTrue();
            }
        };

        var result = await Handler(store, sessions: scripted).HandleAsync(Command("key-1", service: Brake));

        result.Error.ShouldBe(BookingErrors.IdempotencyKeyReused);
        store.SnapshotAppointments().Count.ShouldBe(1);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("fresh-key")]
    public async Task HandleAsync_NoTechnicianFreeAndNobodyElseUsedTheKey_StillReturnsNoResources(string? key)
    {
        var store = Store([Existing(BrakeTech, Bay1, Vf8, Brake)]);

        var result = await Handler(store).HandleAsync(Command(key, service: Brake));

        result.Error!.Code.ShouldBe("no_resources_available");
    }

    [Fact]
    public async Task HandleAsync_NoTechnicianFreeWithoutAKey_DoesNotRecheckAnything()
    {
        var store = Store([Existing(BrakeTech, Bay1, Vf8, Brake)]);
        var rechecks = 0;
        var scripted = new ScriptedBookingSessionFactory(new InMemoryBookingSessionFactory(store))
        {
            Before = (operation, _) =>
            {
                rechecks += operation == ScriptedBookingSessionFactory.Operations.Recheck ? 1 : 0;
                return Task.CompletedTask;
            },
        };

        var result = await Handler(store, sessions: scripted).HandleAsync(Command(null, service: Brake));

        result.Error!.Code.ShouldBe("no_resources_available");
        rechecks.ShouldBe(0);
    }

    [Fact]
    public async Task HandleAsync_KeyExactly24HoursOld_IsTreatedAsNew()
    {
        var store = Store();
        await Handler(store).HandleAsync(Command("key-1"));

        // ExpiresAtUtc is "claimed + 24h" and a key is live only while ExpiresAtUtc > now: at exactly 24h it is expired.
        var later = await Handler(store, now: Now.AddHours(24)).HandleAsync(Command("key-1", vehicle: CrV));

        later.IsSuccess.ShouldBeTrue();
        later.Value.Replayed.ShouldBeFalse();
        store.SnapshotAppointments().Count.ShouldBe(2);
    }

    [Fact]
    public async Task HandleAsync_KeyOneTickYoungerThan24Hours_StillReplays()
    {
        var store = Store();
        var first = await Handler(store).HandleAsync(Command("key-1"));

        var later = await Handler(store, now: Now.AddHours(24).AddTicks(-1)).HandleAsync(Command("key-1"));

        later.IsSuccess.ShouldBeTrue();
        later.Value.Replayed.ShouldBeTrue();
        later.Value.Id.ShouldBe(first.Value.Id);
        store.SnapshotAppointments().Count.ShouldBe(1);
    }

    private static Appointment Existing(Guid technician, Guid bay, Guid vehicle) =>
        Existing(technician, bay, vehicle, OilChange);

    private static Appointment Existing(Guid technician, Guid bay, Guid vehicle, Guid service) =>
        new(Guid.NewGuid(), SaigonId, Customer2, vehicle, service, technician, bay,
            new TimeSlot(NineAm, NineAm.AddMinutes(30)), AppointmentStatus.Confirmed, Created);
}
