namespace Keyloop.Scheduler.Infrastructure.Mock;

/// <summary>In-memory twin of one <c>idempotency_keys</c> row: scope <c>(CustomerId, Key)</c>, payload hash, stored answer.</summary>
public sealed record IdempotencyRecord(
    Guid CustomerId,
    string Key,
    string RequestHash,
    string ResponseBody,
    DateTimeOffset ExpiresAtUtc);
