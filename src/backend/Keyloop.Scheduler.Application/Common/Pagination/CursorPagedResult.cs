namespace Keyloop.Scheduler.Application.Common.Pagination;

public sealed record CursorPagedResult<T>(IReadOnlyList<T> Items, string? NextCursor, bool HasMore);
