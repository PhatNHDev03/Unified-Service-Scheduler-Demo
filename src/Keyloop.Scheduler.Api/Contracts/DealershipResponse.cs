using System.Globalization;
using Keyloop.Scheduler.Application.Lookups;

namespace Keyloop.Scheduler.Api.Contracts;

/// <summary>Public dealership contract. Deliberately omits CreatedBy/UpdatedBy (OWASP API3).</summary>
public sealed record DealershipResponse(
    Guid Id,
    string Name,
    string Address,
    string TimeZone,
    string OpenTime,
    string CloseTime,
    bool IsActive,
    string CreatedAtUtc,
    string UpdatedAtUtc)
{
    private const string LocalTimeFormat = "HH:mm";
    private const string UtcTimestampFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    public static DealershipResponse FromDto(DealershipDto dto) =>
        new(
            dto.Id,
            dto.Name,
            dto.Address,
            dto.TimeZone,
            dto.OpenTime.ToString(LocalTimeFormat, CultureInfo.InvariantCulture),
            dto.CloseTime.ToString(LocalTimeFormat, CultureInfo.InvariantCulture),
            dto.IsActive,
            dto.CreatedAtUtc.UtcDateTime.ToString(UtcTimestampFormat, CultureInfo.InvariantCulture),
            dto.UpdatedAtUtc.UtcDateTime.ToString(UtcTimestampFormat, CultureInfo.InvariantCulture));
}
