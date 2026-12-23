namespace Keyloop.Scheduler.Api.Contracts;

/// <summary>Envelope for small, bounded collections (no cursor). An object, so paging can be added without a breaking change.</summary>
public sealed record ItemsResponse<T>(IReadOnlyList<T> Items);
