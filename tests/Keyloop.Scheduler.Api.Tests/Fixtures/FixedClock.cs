using Keyloop.Scheduler.Application.Abstractions;

namespace Keyloop.Scheduler.Api.Tests.Fixtures;

/// <summary>Deterministic <see cref="IClock"/> for tests: no wall-clock dependence.</summary>
public sealed class FixedClock : IClock
{
    public FixedClock(DateTimeOffset utcNow)
    {
        UtcNow = utcNow;
    }

    public DateTimeOffset UtcNow { get; set; }
}
