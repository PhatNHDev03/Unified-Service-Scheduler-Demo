using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.ValueObjects;

namespace Keyloop.Scheduler.Application.Abstractions.Repositories;

public interface IAppointmentRepository : IReadRepository<Appointment, Guid>
{
    /// <summary>
    /// <c>Confirmed</c> appointments of one dealership that overlap <paramref name="window"/> (half-open), ordered by start.
    /// </summary>
    Task<IReadOnlyList<Appointment>> ListConfirmedOverlappingAsync(
        Guid dealershipId,
        TimeSlot window,
        CancellationToken ct = default);

    /// <summary>
    /// <c>Confirmed</c> appointments of one vehicle, at any dealership (the vehicle exclusion constraint is global),
    /// that overlap <paramref name="window"/> (half-open), ordered by start.
    /// </summary>
    Task<IReadOnlyList<Appointment>> ListConfirmedForVehicleOverlappingAsync(
        Guid vehicleId,
        TimeSlot window,
        CancellationToken ct = default);
}
