namespace Keyloop.Scheduler.Application.Abstractions;

/// <summary>The only source of "now" for application code, so tests can fix time (never call DateTime.UtcNow directly).</summary>
public interface IClock
{
    DateTimeOffset UtcNow { get; }
}
