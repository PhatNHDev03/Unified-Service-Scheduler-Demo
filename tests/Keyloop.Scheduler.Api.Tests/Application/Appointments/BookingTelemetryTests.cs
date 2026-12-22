using Keyloop.Scheduler.Api.Tests.Fixtures;
using Keyloop.Scheduler.Application.Abstractions.Booking;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Domain.ValueObjects;
using Keyloop.Scheduler.Infrastructure.Mock;
using Keyloop.Scheduler.Infrastructure.Persistence.Postgres;
using Npgsql;
using Shouldly;
using static Keyloop.Scheduler.Api.Tests.Fixtures.BookingWorld;

namespace Keyloop.Scheduler.Api.Tests.Application.Appointments;

/// <summary>Spec 006: what the booking handler reports as metrics and spans (isolated meter and source per test).</summary>
public sealed class BookingTelemetryTests
{
    private static LosingRaceBookingSessionFactory Losing(InMemorySchedulerStore store, int losses, string? constraint) =>
        new(new InMemoryBookingSessionFactory(store), store, losses, constraint);

    [Fact]
    public async Task HandleAsync_ConfirmedBooking_CountsOneConfirmedAttemptAndOneDuration()
    {
        using var probe = new TelemetryProbe();

        var result = await Handler(Store(), probe.Telemetry).HandleAsync(Command());

        result.IsSuccess.ShouldBeTrue();
        probe.Sum("booking_attempts_total", ("result", "confirmed")).ShouldBe(1);
        probe.Sum("booking_attempts_total").ShouldBe(1);
        probe.Count("booking_duration_seconds").ShouldBe(1);
        probe.Sum("booking_conflicts_total").ShouldBe(0);
        probe.Sum("booking_retries_total").ShouldBe(0);
    }

    [Fact]
    public async Task HandleAsync_ReplayOfAnIdempotentRequest_CountsReplayedNotConfirmed()
    {
        using var probe = new TelemetryProbe();
        var handler = Handler(Store(), probe.Telemetry);
        await handler.HandleAsync(Command("key-1"));

        await handler.HandleAsync(Command("key-1"));

        probe.Sum("booking_attempts_total", ("result", "confirmed")).ShouldBe(1);
        probe.Sum("booking_attempts_total", ("result", "replayed")).ShouldBe(1);
        probe.Count("booking_duration_seconds").ShouldBe(2);
    }

    [Fact]
    public async Task HandleAsync_NoFreeResources_CountsConflict()
    {
        using var probe = new TelemetryProbe();
        Appointment Busy(Guid tech, Guid bay) => new(
            Guid.NewGuid(), SaigonId, Customer2, Guid.NewGuid(), OilChange, tech, bay,
            new TimeSlot(NineAm, NineAm.AddMinutes(30)), AppointmentStatus.Confirmed, Created);

        var result = await Handler(Store([Busy(Tech1, Bay1), Busy(Tech2, Bay2)]), probe.Telemetry).HandleAsync(Command());

        result.Error!.Code.ShouldBe("no_resources_available");
        probe.Sum("booking_attempts_total", ("result", "conflict")).ShouldBe(1);
    }

    [Fact]
    public async Task HandleAsync_VehicleAlreadyBooked_CountsConflict()
    {
        using var probe = new TelemetryProbe();
        var handler = Handler(Store(), probe.Telemetry);
        await handler.HandleAsync(Command());

        var result = await handler.HandleAsync(Command(start: NineAm.AddMinutes(15)));

        result.Error!.Code.ShouldBe("vehicle_already_booked");
        probe.Sum("booking_attempts_total", ("result", "conflict")).ShouldBe(1);
    }

    [Fact]
    public async Task HandleAsync_RejectedRequests_CountAsInvalid()
    {
        using var probe = new TelemetryProbe();
        var handler = Handler(Store(), probe.Telemetry);

        await handler.HandleAsync(Command(start: NineAm.AddMinutes(10))); // 400 off grid
        await handler.HandleAsync(Command() with { VehicleId = Guid.NewGuid() }); // 404
        await handler.HandleAsync(Command("key-1"));
        await handler.HandleAsync(Command("key-1", start: NineAm.AddMinutes(15))); // 422
        await handler.HandleAsync(Command("")); // 400 bad key

        probe.Sum("booking_attempts_total", ("result", "invalid")).ShouldBe(4);
        probe.Sum("booking_attempts_total", ("result", "confirmed")).ShouldBe(1);
        probe.Count("booking_duration_seconds").ShouldBe(5);
    }

    [Fact]
    public async Task HandleAsync_LostRaceThenRetry_CountsTheConflictTheRetryAndTwoSpans()
    {
        using var probe = new TelemetryProbe();
        var store = Store();

        var result = await Handler(store, probe.Telemetry, Losing(store, 1, BookingConstraints.Technician))
            .HandleAsync(Command());

        result.IsSuccess.ShouldBeTrue();
        probe.Sum("booking_conflicts_total", ("constraint", BookingConstraints.Technician)).ShouldBe(1);
        probe.Sum("booking_retries_total").ShouldBe(1);
        probe.Sum("booking_attempts_total", ("result", "confirmed")).ShouldBe(1);
        var spans = probe.Spans();
        spans.Count.ShouldBe(2);
        spans[0].GetTagItem("attempt").ShouldBe(1);
        spans[0].GetTagItem("constraint").ShouldBe(BookingConstraints.Technician);
        spans[0].Events.Select(e => e.Name).ShouldContain("BookingRetried");
        spans[1].GetTagItem("attempt").ShouldBe(2);
        spans[1].GetTagItem("constraint").ShouldBeNull();
        spans[1].Events.ShouldBeEmpty();
    }

    [Fact]
    public async Task HandleAsync_LostRaceOnTheVehicle_CountsTheConflictButDoesNotRetry()
    {
        using var probe = new TelemetryProbe();
        var store = Store();

        var result = await Handler(store, probe.Telemetry, Losing(store, 1, BookingConstraints.Vehicle))
            .HandleAsync(Command());

        result.Error!.Code.ShouldBe("vehicle_already_booked");
        probe.Sum("booking_conflicts_total", ("constraint", BookingConstraints.Vehicle)).ShouldBe(1);
        probe.Sum("booking_retries_total").ShouldBe(0);
        probe.Sum("booking_attempts_total", ("result", "conflict")).ShouldBe(1);
        probe.Spans().Count.ShouldBe(1);
    }

    [Fact]
    public async Task HandleAsync_DeadlockVictim_IsLabelledDeadlock()
    {
        using var probe = new TelemetryProbe();
        var store = Store();

        await Handler(store, probe.Telemetry, Losing(store, 1, constraint: null)).HandleAsync(Command());

        probe.Sum("booking_conflicts_total", ("constraint", "deadlock")).ShouldBe(1);
        probe.Sum("booking_retries_total").ShouldBe(1);
    }

    /// <summary>Review findings H-12/P-8: waiting too long for a lock (<c>55P03</c>) is not a deadlock and must not look like one.</summary>
    [Theory]
    [InlineData("55P03", "lock_timeout")]
    [InlineData("40P01", "deadlock")]
    public async Task HandleAsync_PostgresGaveUpWaiting_LabelsTheMetricAndTheSpanWithWhatHappened(string sqlState, string label)
    {
        using var probe = new TelemetryProbe();
        var store = Store();
        // The exception travels through the same translation the PostgreSQL session uses.
        var error = new PostgresException("scripted", "ERROR", "ERROR", sqlState);
        var sessions = new ScriptedBookingSessionFactory(
            new InMemoryBookingSessionFactory(store),
            (operation, session) => operation == ScriptedBookingSessionFactory.Operations.Commit && session == 1
                ? Task.FromException(PostgresConflicts.AsConflict(error)!)
                : Task.CompletedTask);

        var result = await Handler(store, probe.Telemetry, sessions).HandleAsync(Command());

        result.IsSuccess.ShouldBeTrue();
        probe.Sum("booking_conflicts_total", ("constraint", label)).ShouldBe(1);
        probe.Sum("booking_conflicts_total").ShouldBe(1);
        probe.Spans()[0].GetTagItem("constraint").ShouldBe(label);
    }

    [Fact]
    public async Task HandleAsync_AllAttemptsLost_CountsThreeConflictsTwoRetriesThreeSpansAndOneConflictResult()
    {
        using var probe = new TelemetryProbe();
        var store = Store();

        var result = await Handler(store, probe.Telemetry, Losing(store, 3, BookingConstraints.Bay)).HandleAsync(Command());

        result.Error!.Code.ShouldBe("booking_contention");
        probe.Sum("booking_conflicts_total", ("constraint", BookingConstraints.Bay)).ShouldBe(3);
        probe.Sum("booking_retries_total").ShouldBe(2);
        probe.Sum("booking_attempts_total", ("result", "conflict")).ShouldBe(1);
        probe.Spans().Select(s => s.GetTagItem("attempt")).ShouldBe([1, 2, 3]);
    }

    [Fact]
    public async Task HandleAsync_AllAttemptsLost_TheLastSpanCarriesTheConstraintButNoRetryEvent()
    {
        using var probe = new TelemetryProbe();
        var store = Store();

        await Handler(store, probe.Telemetry, Losing(store, 3, BookingConstraints.Bay)).HandleAsync(Command());

        var spans = probe.Spans();
        spans.Count.ShouldBe(3);
        spans.ShouldAllBe(s => (string?)s.GetTagItem("constraint") == BookingConstraints.Bay);
        spans[0].Events.Select(e => e.Name).ShouldContain("BookingRetried");
        spans[1].Events.Select(e => e.Name).ShouldContain("BookingRetried");
        spans[2].Events.ShouldBeEmpty();
    }

    [Fact]
    public async Task HandleAsync_AnUnexpectedExceptionInTheStore_IsStillCountedAsErrorWithItsDuration()
    {
        using var probe = new TelemetryProbe();
        var store = Store();
        var scripted = new ScriptedBookingSessionFactory(new InMemoryBookingSessionFactory(store), (operation, _) =>
            operation == ScriptedBookingSessionFactory.Operations.Technicians
                ? Task.FromException(new InvalidOperationException("store is down"))
                : Task.CompletedTask);

        await Should.ThrowAsync<InvalidOperationException>(
            () => Handler(store, probe.Telemetry, scripted).HandleAsync(Command()));

        probe.Sum("booking_attempts_total", ("result", "error")).ShouldBe(1);
        probe.Sum("booking_attempts_total").ShouldBe(1);
        probe.Count("booking_duration_seconds").ShouldBe(1);
    }

    [Fact]
    public async Task HandleAsync_CancellationOfTheRequest_IsNotCountedAsAnError()
    {
        using var probe = new TelemetryProbe();
        var store = Store();
        using var cts = new CancellationTokenSource();
        var scripted = new ScriptedBookingSessionFactory(new InMemoryBookingSessionFactory(store), (operation, _) =>
        {
            if (operation != ScriptedBookingSessionFactory.Operations.Technicians)
            {
                return Task.CompletedTask;
            }

            cts.Cancel(); // the client disconnected while we were working
            return Task.FromException(new OperationCanceledException(cts.Token));
        });

        await Should.ThrowAsync<OperationCanceledException>(
            () => Handler(store, probe.Telemetry, scripted).HandleAsync(Command(), cts.Token));

        probe.Sum("booking_attempts_total", ("result", "error")).ShouldBe(0);
        probe.Sum("booking_attempts_total", ("result", "cancelled")).ShouldBe(1);
    }

    [Fact]
    public async Task HandleAsync_IdempotencyClaimLosesARace_RetriesAndLabelsTheKeyConstraint()
    {
        using var probe = new TelemetryProbe();
        var store = Store();
        var scripted = new ScriptedBookingSessionFactory(new InMemoryBookingSessionFactory(store), (operation, session) =>
            operation == ScriptedBookingSessionFactory.Operations.Claim && session == 1
                ? Task.FromException(new BookingConflictException(BookingConstraints.IdempotencyKey))
                : Task.CompletedTask);

        var result = await Handler(store, probe.Telemetry, scripted).HandleAsync(Command("key-1"));

        result.IsSuccess.ShouldBeTrue();
        scripted.SessionsBegun.ShouldBe(2);
        probe.Sum("booking_conflicts_total", ("constraint", BookingConstraints.IdempotencyKey)).ShouldBe(1);
        probe.Sum("booking_retries_total").ShouldBe(1);
        probe.Sum("booking_attempts_total", ("result", "confirmed")).ShouldBe(1);
    }

    [Fact]
    public async Task HandleAsync_IdempotencyClaimAlwaysLosesTheRace_ReturnsContentionAfterThreeAttempts()
    {
        using var probe = new TelemetryProbe();
        var store = Store();
        var scripted = new ScriptedBookingSessionFactory(new InMemoryBookingSessionFactory(store), (operation, _) =>
            operation == ScriptedBookingSessionFactory.Operations.Claim
                ? Task.FromException(new BookingConflictException(BookingConstraints.IdempotencyKey))
                : Task.CompletedTask);

        var result = await Handler(store, probe.Telemetry, scripted).HandleAsync(Command("key-1"));

        result.Error!.Code.ShouldBe("booking_contention");
        scripted.SessionsBegun.ShouldBe(3);
        probe.Sum("booking_conflicts_total", ("constraint", BookingConstraints.IdempotencyKey)).ShouldBe(3);
        probe.Sum("booking_attempts_total", ("result", "conflict")).ShouldBe(1);
    }

    [Fact]
    public async Task HandleAsync_CommitLosesTheIdempotencyKeyRace_LabelsThePrimaryKeyConstraintAndRetries()
    {
        using var probe = new TelemetryProbe();
        var store = Store();
        var losing = new LosingRaceBookingSessionFactory(
            new InMemoryBookingSessionFactory(store), store, 1, BookingConstraints.IdempotencyKey);

        var result = await Handler(store, probe.Telemetry, losing).HandleAsync(Command("key-1"));

        result.IsSuccess.ShouldBeTrue();
        probe.Sum("booking_conflicts_total", ("constraint", "pk_idempotency_keys")).ShouldBe(1);
        probe.Sum("booking_retries_total").ShouldBe(1);
    }

    [Fact]
    public async Task HandleAsync_TheMetricNeverChangesTheOutcome_WhenNobodyListens()
    {
        var withoutListeners = new TelemetryProbe();
        var telemetry = withoutListeners.Telemetry;
        withoutListeners.Dispose();

        var result = await Handler(Store(), telemetry).HandleAsync(Command());

        result.IsSuccess.ShouldBeTrue();
    }
}
