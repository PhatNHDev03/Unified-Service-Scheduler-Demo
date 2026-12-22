namespace Keyloop.Scheduler.Application.Abstractions;

/// <summary>
/// Asks the database one trivial question to prove it can be reached and answers. The readiness endpoint (spec 006) uses it,
/// so the Api project knows nothing about PostgreSQL or EF Core.
/// </summary>
public interface IDatabaseProbe
{
    /// <summary>Completes when the database answered a real round trip; throws when it cannot be reached or does not answer in time.</summary>
    Task PingAsync(CancellationToken ct = default);
}
