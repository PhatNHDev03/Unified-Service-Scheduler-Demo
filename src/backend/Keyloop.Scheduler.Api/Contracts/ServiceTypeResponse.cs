using Keyloop.Scheduler.Application.Lookups;

namespace Keyloop.Scheduler.Api.Contracts;

/// <summary>Public service type contract. Deliberately omits the required skill (internal matching detail).</summary>
public sealed record ServiceTypeResponse(Guid Id, string Name, int DurationMinutes, string RequiredBayType)
{
    public static ServiceTypeResponse FromDto(ServiceTypeDto dto) =>
        new(dto.Id, dto.Name, dto.DurationMinutes, dto.RequiredBayType.ToString());
}
