using Keyloop.Scheduler.Application.Abstractions;

namespace Keyloop.Scheduler.Infrastructure;

public sealed class SystemClock : IClock
{
    /// <summary>
    /// Whole microseconds. .NET counts 100 ns ticks but PostgreSQL <c>timestamptz</c> keeps microseconds, so a time with extra
    /// digits would come back from the database slightly different from the one we answered the booking with (review C-7).
    /// </summary>
    public DateTimeOffset UtcNow
    {
        get
        {
            var now = DateTimeOffset.UtcNow;
            return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
        }
    }
}
