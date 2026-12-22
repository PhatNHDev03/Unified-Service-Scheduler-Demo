using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Domain.ValueObjects;
using Shouldly;

namespace Keyloop.Scheduler.Domain.Tests.Entities;

public sealed class AppointmentTests
{
    private static readonly Guid Id = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset Created = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSlot Slot = new(
        new DateTimeOffset(2027, 1, 12, 2, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2027, 1, 12, 3, 0, 0, TimeSpan.Zero));

    private static Appointment Create(
        AppointmentStatus status = AppointmentStatus.Confirmed,
        DateTimeOffset? cancelledAt = null,
        Guid? technicianId = null) =>
        new(Id, Id, Id, Id, Id, technicianId ?? Id, Id, Slot, status, Created, cancelledAt);

    [Fact]
    public void Constructor_Confirmed_InitializesProperties()
    {
        var appointment = Create();

        appointment.Slot.ShouldBe(Slot);
        appointment.Status.ShouldBe(AppointmentStatus.Confirmed);
        appointment.CreatedAtUtc.ShouldBe(Created);
        appointment.CancelledAtUtc.ShouldBeNull();
    }

    [Fact]
    public void Constructor_CancelledWithTimestamp_IsAccepted()
    {
        var cancelledAt = Created.AddDays(1);

        var appointment = Create(AppointmentStatus.Cancelled, cancelledAt);

        appointment.Status.ShouldBe(AppointmentStatus.Cancelled);
        appointment.CancelledAtUtc.ShouldBe(cancelledAt);
    }

    [Fact]
    public void Constructor_CancelledWithoutTimestamp_Throws() =>
        Should.Throw<ArgumentException>(() => Create(AppointmentStatus.Cancelled));

    [Fact]
    public void Constructor_ConfirmedWithCancelledTimestamp_Throws() =>
        Should.Throw<ArgumentException>(() => Create(AppointmentStatus.Confirmed, Created.AddDays(1)));

    [Fact]
    public void Constructor_CancelledBeforeCreated_Throws() =>
        Should.Throw<ArgumentException>(() => Create(AppointmentStatus.Cancelled, Created.AddSeconds(-1)));

    [Fact]
    public void Constructor_UndefinedStatus_Throws() =>
        Should.Throw<ArgumentException>(() => Create((AppointmentStatus)99));

    [Fact]
    public void Constructor_EmptyId_Throws() =>
        Should.Throw<ArgumentException>(() => Create(technicianId: Guid.Empty));

    [Fact]
    public void Cancel_Confirmed_ReturnsCancelledCopyWithTheTimestamp()
    {
        var appointment = Create();
        var now = Created.AddDays(2);

        var cancelled = appointment.Cancel(now);

        cancelled.Status.ShouldBe(AppointmentStatus.Cancelled);
        cancelled.CancelledAtUtc.ShouldBe(now);
        cancelled.Id.ShouldBe(appointment.Id);
        cancelled.Slot.ShouldBe(appointment.Slot);
        cancelled.TechnicianId.ShouldBe(appointment.TechnicianId);
        cancelled.CreatedAtUtc.ShouldBe(appointment.CreatedAtUtc);
    }

    [Fact]
    public void Cancel_Confirmed_LeavesTheOriginalUnchanged()
    {
        var appointment = Create();

        appointment.Cancel(Created.AddDays(2));

        appointment.Status.ShouldBe(AppointmentStatus.Confirmed);
        appointment.CancelledAtUtc.ShouldBeNull();
    }

    [Fact]
    public void Cancel_AlreadyCancelled_KeepsTheFirstTimestamp()
    {
        var first = Created.AddDays(1);
        var appointment = Create(AppointmentStatus.Cancelled, first);

        var again = appointment.Cancel(Created.AddDays(5));

        again.Status.ShouldBe(AppointmentStatus.Cancelled);
        again.CancelledAtUtc.ShouldBe(first);
    }

    [Fact]
    public void Cancel_ClockBehindTheCreationTime_ClampsToCreatedAtInsteadOfThrowing()
    {
        // Clock skew between two servers must not turn a DELETE into a 500.
        var cancelled = Create().Cancel(Created.AddDays(-1));

        cancelled.Status.ShouldBe(AppointmentStatus.Cancelled);
        cancelled.CancelledAtUtc.ShouldBe(Created);
    }

    [Theory]
    [InlineData(-1, true)] // started one minute ago
    [InlineData(0, true)] // starts exactly now
    [InlineData(1, false)] // starts in one minute
    public void HasStarted_ComparesTheStartWithNow(int minutesUntilStart, bool expected)
    {
        var now = Slot.Start.AddMinutes(-minutesUntilStart);

        Create().HasStarted(now).ShouldBe(expected);
    }
}
