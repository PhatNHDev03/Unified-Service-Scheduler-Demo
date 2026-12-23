using Keyloop.Scheduler.Application.Abstractions.Repositories;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Domain.ValueObjects;

namespace Keyloop.Scheduler.Infrastructure.Mock;

public sealed class InMemoryAppointmentRepository : InMemoryRepositoryBase<Appointment, Guid>, IAppointmentRepository
{
    private readonly InMemorySchedulerStore _store;

    public InMemoryAppointmentRepository(InMemorySchedulerStore store)
    {
        _store = store;
    }

    // Mirrors the Phase 2 SQL: WHERE dealership_id = @d AND status = 'Confirmed'
    //   AND tstzrange(start_utc, end_utc, '[)') && tstzrange(@from, @to, '[)') ORDER BY start_utc.
    public Task<IReadOnlyList<Appointment>> ListConfirmedOverlappingAsync(
        Guid dealershipId,
        TimeSlot window,
        CancellationToken ct = default)
    {
        IReadOnlyList<Appointment> appointments = Snapshot()
            .Where(a => a.DealershipId == dealershipId
                        && a.Status == AppointmentStatus.Confirmed
                        && a.Slot.Overlaps(window))
            .OrderBy(a => a.Slot.Start)
            .ToList();
        return Task.FromResult(appointments);
    }

    // Mirrors the SQL: WHERE vehicle_id = @v AND status = 'Confirmed' AND tstzrange(...) && tstzrange(@from, @to) ORDER BY start_utc.
    public Task<IReadOnlyList<Appointment>> ListConfirmedForVehicleOverlappingAsync(
        Guid vehicleId,
        TimeSlot window,
        CancellationToken ct = default)
    {
        IReadOnlyList<Appointment> appointments = Snapshot()
            .Where(a => a.VehicleId == vehicleId
                        && a.Status == AppointmentStatus.Confirmed
                        && a.Slot.Overlaps(window))
            .OrderBy(a => a.Slot.Start)
            .ToList();
        return Task.FromResult(appointments);
    }

    protected override IReadOnlyList<Appointment> Snapshot() => _store.SnapshotAppointments();
}
