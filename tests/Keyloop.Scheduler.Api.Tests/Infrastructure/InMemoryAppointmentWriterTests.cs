using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Domain.ValueObjects;
using Keyloop.Scheduler.Infrastructure.Mock;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Infrastructure;

/// <summary>
/// Spec 004: "a second cancel changes nothing". The store's cancel is conditional (the in-memory twin of
/// <c>UPDATE ... WHERE status = 'Confirmed'</c>), so a later cancel can never overwrite the first <c>cancelled_at</c>.
/// </summary>
public sealed class InMemoryAppointmentWriterTests
{
    private static readonly Guid Saigon = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset Created = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Start = new(2027, 1, 12, 2, 0, 0, TimeSpan.Zero);

    private static Appointment Confirmed(Guid? id = null) =>
        new(id ?? Guid.NewGuid(), Saigon, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            new TimeSlot(Start, Start.AddMinutes(30)), AppointmentStatus.Confirmed, Created);

    private static InMemorySchedulerStore StoreWith(params Appointment[] appointments) =>
        new([new Dealership(Saigon, "Saigon", "1 Street", "UTC", new TimeOnly(8, 0), new TimeOnly(17, 0), Created)],
            appointments: appointments);

    [Fact]
    public void TryCancelAppointment_ConfirmedRow_ReplacesItAndReturnsTrue()
    {
        var appointment = Confirmed();
        var store = StoreWith(appointment);

        var changed = store.TryCancelAppointment(appointment.Cancel(Now));

        changed.ShouldBeTrue();
        var stored = store.SnapshotAppointments().ShouldHaveSingleItem();
        stored.Status.ShouldBe(AppointmentStatus.Cancelled);
        stored.CancelledAtUtc.ShouldBe(Now);
    }

    [Fact]
    public void TryCancelAppointment_CalledTwiceWithDifferentTimestamps_SecondReturnsFalseAndKeepsTheFirstTimestamp()
    {
        var appointment = Confirmed();
        var store = StoreWith(appointment);
        store.TryCancelAppointment(appointment.Cancel(Now)).ShouldBeTrue();

        var secondChanged = store.TryCancelAppointment(appointment.Cancel(Now.AddHours(1)));

        secondChanged.ShouldBeFalse();
        var stored = store.SnapshotAppointments().ShouldHaveSingleItem();
        stored.Status.ShouldBe(AppointmentStatus.Cancelled);
        stored.CancelledAtUtc.ShouldBe(Now);
    }

    [Fact]
    public async Task CancelAsync_CalledTwiceWithDifferentTimestamps_StoresOnlyTheFirstCancel()
    {
        var appointment = Confirmed();
        var store = StoreWith(appointment);
        var writer = new InMemoryAppointmentWriter(store);

        await writer.CancelAsync(appointment.Cancel(Now));
        await writer.CancelAsync(appointment.Cancel(Now.AddHours(1)));

        var stored = store.SnapshotAppointments().ShouldHaveSingleItem();
        stored.CancelledAtUtc.ShouldBe(Now);
    }

    [Fact]
    public void TryCancelAppointment_ARowThatIsAlreadyCancelled_IsNeverReplaced()
    {
        var alreadyCancelled = Confirmed().Cancel(Now);
        var store = StoreWith(alreadyCancelled);

        var changed = store.TryCancelAppointment(alreadyCancelled.Cancel(Now.AddDays(1)));
        var forcedLater = new Appointment(
            alreadyCancelled.Id, Saigon, alreadyCancelled.CustomerId, alreadyCancelled.VehicleId, alreadyCancelled.ServiceTypeId,
            alreadyCancelled.TechnicianId, alreadyCancelled.ServiceBayId, alreadyCancelled.Slot,
            AppointmentStatus.Cancelled, Created, Now.AddDays(2)); // a different cancelled copy of the same row
        var changedAgain = store.TryCancelAppointment(forcedLater);

        changed.ShouldBeFalse();
        changedAgain.ShouldBeFalse();
        store.SnapshotAppointments().ShouldHaveSingleItem().CancelledAtUtc.ShouldBe(Now);
    }

    [Fact]
    public void TryCancelAppointment_UnknownId_ReturnsFalseAndChangesNothing()
    {
        var existing = Confirmed();
        var store = StoreWith(existing);

        var changed = store.TryCancelAppointment(Confirmed().Cancel(Now));

        changed.ShouldBeFalse();
        store.SnapshotAppointments().ShouldHaveSingleItem().Status.ShouldBe(AppointmentStatus.Confirmed);
    }

    [Fact]
    public void TryCancelAppointment_OnlyTouchesTheRowWithThatId()
    {
        var target = Confirmed();
        var neighbour = Confirmed();
        var store = StoreWith(target, neighbour);

        store.TryCancelAppointment(target.Cancel(Now));

        store.SnapshotAppointments().Single(a => a.Id == neighbour.Id).Status.ShouldBe(AppointmentStatus.Confirmed);
        store.SnapshotAppointments().Single(a => a.Id == target.Id).Status.ShouldBe(AppointmentStatus.Cancelled);
    }
}
