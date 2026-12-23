using Keyloop.Scheduler.Infrastructure;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Infrastructure;

/// <summary>Review finding C-7: .NET counts 100 ns ticks, PostgreSQL <c>timestamptz</c> keeps microseconds.</summary>
public sealed class SystemClockTests
{
    [Fact]
    public void UtcNow_IsAWholeNumberOfMicroseconds_SoWhatWeReturnIsWhatPostgreSqlStores()
    {
        var clock = new SystemClock();

        for (var i = 0; i < 2000; i++)
        {
            (clock.UtcNow.Ticks % TimeSpan.TicksPerMicrosecond).ShouldBe(0);
        }
    }

    [Fact]
    public void UtcNow_StaysUtcAndCloseToTheSystemClock()
    {
        var clock = new SystemClock();

        var now = clock.UtcNow;

        now.Offset.ShouldBe(TimeSpan.Zero);
        (DateTimeOffset.UtcNow - now).ShouldBeLessThan(TimeSpan.FromSeconds(1));
    }
}
