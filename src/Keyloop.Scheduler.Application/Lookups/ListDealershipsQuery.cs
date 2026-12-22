namespace Keyloop.Scheduler.Application.Lookups;

public sealed record ListDealershipsQuery(
    int Limit = ListDealershipsQuery.DefaultLimit,
    string? Cursor = null,
    bool? IsActive = null)
{
    public const int DefaultLimit = 20;
    public const int MaxLimit = 100;
}

public sealed record DealershipDto(
    Guid Id,
    string Name,
    string Address,
    string TimeZone,
    TimeOnly OpenTime,
    TimeOnly CloseTime,
    bool IsActive,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);
