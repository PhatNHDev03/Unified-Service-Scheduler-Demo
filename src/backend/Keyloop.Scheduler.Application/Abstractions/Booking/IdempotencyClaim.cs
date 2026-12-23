namespace Keyloop.Scheduler.Application.Abstractions.Booking;

public enum IdempotencyOutcome
{
    /// <summary>Nobody used this key (or it expired): go on and book.</summary>
    Claimed,

    /// <summary>Same key, same payload, already answered: return the stored response.</summary>
    Replay,

    /// <summary>Same key, different payload: refuse.</summary>
    PayloadMismatch,
}

/// <summary>Result of claiming an <c>Idempotency-Key</c> inside a booking transaction.</summary>
public sealed record IdempotencyClaim(IdempotencyOutcome Outcome, string? StoredResponse = null)
{
    public static IdempotencyClaim Claimed { get; } = new(IdempotencyOutcome.Claimed);

    public static IdempotencyClaim PayloadMismatch { get; } = new(IdempotencyOutcome.PayloadMismatch);

    public static IdempotencyClaim Replay(string storedResponse) => new(IdempotencyOutcome.Replay, storedResponse);
}
