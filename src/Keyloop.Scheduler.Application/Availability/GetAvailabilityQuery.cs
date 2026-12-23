namespace Keyloop.Scheduler.Application.Availability;

/// <param name="Date">Dealership-local calendar date (A7).</param>
public sealed record GetAvailabilityQuery(Guid DealershipId, Guid ServiceTypeId, DateOnly Date);

public sealed record AvailabilityDto(
    Guid DealershipId,
    Guid ServiceTypeId,
    DateOnly Date,
    string TimeZone,
    int DurationMinutes,
    IReadOnlyList<SlotDto> Slots);

public sealed record SlotDto(DateTimeOffset StartUtc, DateTimeOffset EndUtc);
