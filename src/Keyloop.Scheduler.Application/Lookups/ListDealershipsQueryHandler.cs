using Keyloop.Scheduler.Application.Abstractions.Messaging;
using Keyloop.Scheduler.Application.Abstractions.Repositories;
using Keyloop.Scheduler.Application.Common.Pagination;
using Keyloop.Scheduler.Domain.Errors;

namespace Keyloop.Scheduler.Application.Lookups;

public sealed class ListDealershipsQueryHandler
    : IQueryHandler<ListDealershipsQuery, CursorPagedResult<DealershipDto>>
{
    private readonly IDealershipRepository _dealershipRepository;

    public ListDealershipsQueryHandler(IDealershipRepository dealershipRepository)
    {
        _dealershipRepository = dealershipRepository;
    }

    public async Task<Result<CursorPagedResult<DealershipDto>>> HandleAsync(
        ListDealershipsQuery query,
        CancellationToken ct = default)
    {
        var effectiveLimit = Math.Clamp(query.Limit, 1, ListDealershipsQuery.MaxLimit);
        Guid? afterId = DealershipCursor.TryDecode(query.Cursor, out var parsedId) ? parsedId : null;

        var fetched = await _dealershipRepository.ListPageAsync(effectiveLimit + 1, afterId, query.IsActive, ct);

        var hasMore = fetched.Count > effectiveLimit;
        var page = hasMore ? fetched.Take(effectiveLimit).ToList() : fetched;
        var nextCursor = hasMore ? DealershipCursor.Encode(page[^1].Id) : null;

        var items = page
            .Select(d => new DealershipDto(
                d.Id,
                d.Name,
                d.Address,
                d.TimeZone,
                d.OpenTime,
                d.CloseTime,
                d.IsActive,
                d.CreatedAtUtc,
                d.UpdatedAtUtc))
            .ToList();

        return Result.Success(new CursorPagedResult<DealershipDto>(items, nextCursor, hasMore));
    }
}
