using Keyloop.Scheduler.Api.Tests.Fixtures;
using Keyloop.Scheduler.Application.Appointments;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Domain.ValueObjects;
using Keyloop.Scheduler.Infrastructure.Mock;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Application.Appointments;

public sealed class CancelAppointmentCommandHandlerTests
{
    private static readonly Guid AppointmentId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid Any = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset Created = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Start = new(2027, 1, 12, 2, 0, 0, TimeSpan.Zero);

    private static Appointment Booking(
        AppointmentStatus status = AppointmentStatus.Confirmed,
        DateTimeOffset? cancelledAt = null) =>
        new(
            AppointmentId, Any, Any, Any, Any, Any, Any,
            new TimeSlot(Start, Start.AddMinutes(30)), status, Created, cancelledAt);

    private static (CancelAppointmentCommandHandler Handler, InMemorySchedulerStore Store) Create(
        Appointment? existing, DateTimeOffset now)
    {
        var store = new InMemorySchedulerStore([], appointments: existing is null ? [] : [existing]);
        var handler = new CancelAppointmentCommandHandler(
            new InMemoryAppointmentRepository(store),
            new InMemoryAppointmentWriter(store),
            new FixedClock(now));
        return (handler, store);
    }

    [Fact]
    public async Task HandleAsync_FutureConfirmedAppointment_CancelsItAtNow()
    {
        var now = Created.AddDays(3);
        var (handler, store) = Create(Booking(), now);

        var result = await handler.HandleAsync(new CancelAppointmentCommand(AppointmentId));

        result.IsSuccess.ShouldBeTrue();
        result.Value.Status.ShouldBe(AppointmentStatus.Cancelled);
        var stored = store.SnapshotAppointments().ShouldHaveSingleItem();
        stored.Status.ShouldBe(AppointmentStatus.Cancelled);
        stored.CancelledAtUtc.ShouldBe(now);
    }

    [Fact]
    public async Task HandleAsync_ClockBehindTheCreationTime_CancelsAndStoresTheCreationTimeInsteadOfFailing()
    {
        // Two servers with skewed clocks: the cancel must give 204 (success), not a 500.
        var (handler, store) = Create(Booking(), Created.AddSeconds(-5));

        var result = await handler.HandleAsync(new CancelAppointmentCommand(AppointmentId));

        result.IsSuccess.ShouldBeTrue();
        store.SnapshotAppointments().ShouldHaveSingleItem().CancelledAtUtc.ShouldBe(Created);
    }

    [Fact]
    public async Task HandleAsync_AlreadyCancelled_SucceedsWithoutChangingTheTimestamp()
    {
        var first = Created.AddDays(1);
        var (handler, store) = Create(Booking(AppointmentStatus.Cancelled, first), Created.AddDays(3));

        var result = await handler.HandleAsync(new CancelAppointmentCommand(AppointmentId));

        result.IsSuccess.ShouldBeTrue();
        store.SnapshotAppointments().Single().CancelledAtUtc.ShouldBe(first);
    }

    [Fact]
    public async Task HandleAsync_CancelledAppointmentWhoseStartHasPassed_StillSucceeds()
    {
        // The "already cancelled" check comes before the "already started" check.
        var (handler, _) = Create(Booking(AppointmentStatus.Cancelled, Created.AddDays(1)), Start.AddDays(5));

        var result = await handler.HandleAsync(new CancelAppointmentCommand(AppointmentId));

        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task HandleAsync_UnknownId_ReturnsNotFound()
    {
        var (handler, _) = Create(existing: null, Created);

        var result = await handler.HandleAsync(new CancelAppointmentCommand(AppointmentId));

        result.Error.ShouldBe(BookingErrors.AppointmentNotFound);
    }

    [Theory]
    [InlineData(0)] // starts exactly now
    [InlineData(-30)] // started half an hour ago
    [InlineData(-60 * 24)] // yesterday
    public async Task HandleAsync_ConfirmedAppointmentThatHasStarted_ReturnsConflictAndKeepsItConfirmed(int minutesUntilStart)
    {
        var (handler, store) = Create(Booking(), Start.AddMinutes(-minutesUntilStart));

        var result = await handler.HandleAsync(new CancelAppointmentCommand(AppointmentId));

        result.Error.ShouldBe(BookingErrors.AppointmentAlreadyStarted);
        store.SnapshotAppointments().Single().Status.ShouldBe(AppointmentStatus.Confirmed);
    }

    [Fact]
    public async Task HandleAsync_OneMinuteBeforeStart_CancelsIt()
    {
        var (handler, _) = Create(Booking(), Start.AddMinutes(-1));

        var result = await handler.HandleAsync(new CancelAppointmentCommand(AppointmentId));

        result.IsSuccess.ShouldBeTrue();
    }
}
