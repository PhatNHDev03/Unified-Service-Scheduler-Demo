using Keyloop.Scheduler.Application.Availability;

namespace Keyloop.Scheduler.Api.Contracts;

public sealed record AvailabilityResponse(
    Guid DealershipId,
    Guid ServiceTypeId,
    DateOnly Date,
    string TimeZone,
    int DurationMinutes,
    IReadOnlyList<SlotResponse> Slots)
{
    public static AvailabilityResponse FromDto(AvailabilityDto dto) =>
        new(
            dto.DealershipId,
            dto.ServiceTypeId,
            dto.Date,
            dto.TimeZone,
            dto.DurationMinutes,
            dto.Slots.Select(SlotResponse.FromDto).ToList());
}

/// <summary>UTC instants as <see cref="DateTime"/> (Kind=Utc) so JSON ends with "Z", not "+00:00", as in the HLD example.</summary>
public sealed record SlotResponse(DateTime StartUtc, DateTime EndUtc)
{
    public static SlotResponse FromDto(SlotDto dto) => new(dto.StartUtc.UtcDateTime, dto.EndUtc.UtcDateTime);
}
