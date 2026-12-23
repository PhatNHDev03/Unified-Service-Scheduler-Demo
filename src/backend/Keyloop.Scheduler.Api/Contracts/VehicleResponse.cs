using Keyloop.Scheduler.Application.Lookups;

namespace Keyloop.Scheduler.Api.Contracts;

/// <summary>Public vehicle contract. The owner id is not repeated: it is already in the request path.</summary>
public sealed record VehicleResponse(Guid Id, string Vin, string Make, string Model, int Year)
{
    public static VehicleResponse FromDto(VehicleDto dto) =>
        new(dto.Id, dto.Vin, dto.Make, dto.Model, dto.Year);
}
