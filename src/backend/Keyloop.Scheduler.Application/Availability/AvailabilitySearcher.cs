using Keyloop.Scheduler.Application.Abstractions;
using Keyloop.Scheduler.Application.Abstractions.Repositories;
using Keyloop.Scheduler.Application.Common;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Services;
using Keyloop.Scheduler.Domain.ValueObjects;

namespace Keyloop.Scheduler.Application.Availability;

/// <summary>
/// Loads one dealership-day and runs <see cref="AvailabilityCalculator"/>. Shared by <c>GET /v1/availability</c>
/// and by booking (to suggest alternatives when a slot is taken), so both always agree.
/// </summary>
public sealed class AvailabilitySearcher
{
    private readonly ITechnicianRepository _technicians;
    private readonly IServiceBayRepository _bays;
    private readonly IAppointmentRepository _appointments;
    private readonly IClock _clock;

    public AvailabilitySearcher(
        ITechnicianRepository technicians,
        IServiceBayRepository bays,
        IAppointmentRepository appointments,
        IClock clock)
    {
        _technicians = technicians;
        _bays = bays;
        _appointments = appointments;
        _clock = clock;
    }

    public async Task<IReadOnlyList<TimeSlot>> FindFreeSlotsAsync(
        Dealership dealership,
        ServiceType serviceType,
        DateOnly localDate,
        CancellationToken ct = default)
    {
        // Closed that day (clock-change gap): nothing to offer, and nothing to load.
        if (DealershipCalendar.OpeningWindow(dealership, localDate) is not { } openingWindow)
        {
            return [];
        }

        return await FindFreeSlotsAsync(dealership, serviceType, openingWindow, ct);
    }

    /// <summary>
    /// Free slots that the given vehicle can also take: slots overlapping that vehicle's own <c>Confirmed</c> appointments
    /// are dropped (its exclusion constraint is global, so a suggestion there would be refused as <c>vehicle_already_booked</c>).
    /// </summary>
    public async Task<IReadOnlyList<TimeSlot>> FindFreeSlotsForVehicleAsync(
        Dealership dealership,
        ServiceType serviceType,
        DateOnly localDate,
        Guid vehicleId,
        CancellationToken ct = default)
    {
        if (DealershipCalendar.OpeningWindow(dealership, localDate) is not { } openingWindow)
        {
            return [];
        }

        var free = await FindFreeSlotsAsync(dealership, serviceType, openingWindow, ct);
        var own = await _appointments.ListConfirmedForVehicleOverlappingAsync(vehicleId, openingWindow, ct);

        return free.Where(slot => !own.Any(a => a.Slot.Overlaps(slot))).ToList();
    }

    private async Task<IReadOnlyList<TimeSlot>> FindFreeSlotsAsync(
        Dealership dealership,
        ServiceType serviceType,
        TimeSlot openingWindow,
        CancellationToken ct)
    {
        var technicians = await _technicians.ListActiveBySkillAsync(dealership.Id, serviceType.RequiredSkillId, ct);
        var bays = await _bays.ListActiveByTypeAsync(dealership.Id, serviceType.RequiredBayType, ct);
        var appointments = await _appointments.ListConfirmedOverlappingAsync(dealership.Id, openingWindow, ct);

        return AvailabilityCalculator.FindFreeSlots(
            openingWindow,
            TimeSpan.FromMinutes(serviceType.DurationMinutes),
            _clock.UtcNow,
            technicians.Select(t => t.Id).ToList(),
            bays.Select(b => b.Id).ToList(),
            appointments);
    }
}
