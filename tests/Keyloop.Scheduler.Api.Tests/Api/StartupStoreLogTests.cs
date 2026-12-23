using Keyloop.Scheduler.Api.Tests.Fixtures;
using Microsoft.Extensions.Logging;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Api;

/// <summary>Review finding H-5: whoever starts the API can read from its log which store it is using.</summary>
public sealed class StartupStoreLogTests
{
    private const int StoreSelected = 2000;
    private const int StoreUnreachableAtStartup = 2001;

    [Fact]
    public void Startup_WithoutAConnectionString_SaysTheStoreIsInMemory()
    {
        var logs = new CapturingLoggerProvider();
        using var factory = new SchedulerApiFactory { ConfigureLogging = logging => logging.AddProvider(logs) };

        using var client = factory.CreateClient();

        var entry = logs.Entries.Where(e => e.EventId.Id == StoreSelected).ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Information);
        entry.Message.ShouldContain("in-memory");
    }

    [Fact]
    public void Startup_WhenPostgresCannotBeReached_NamesTheServerAndSaysWhatToDoWithoutPrintingThePassword()
    {
        var logs = new CapturingLoggerProvider();
        using var factory = new SchedulerApiFactory
        {
            // Port 1 has no PostgreSQL: the start fails, which needs no Docker.
            ConnectionString = "Host=127.0.0.1;Port=1;Database=keyloop_x;Username=someone;Password=not-for-the-log;Timeout=2",
            ConfigureLogging = logging => logging.AddProvider(logs),
        };

        Should.Throw<Exception>(() => factory.CreateClient());

        var selected = logs.Entries.Where(e => e.EventId.Id == StoreSelected).ShouldHaveSingleItem();
        selected.Message.ShouldContain("PostgreSQL 127.0.0.1:1/keyloop_x");
        var unreachable = logs.Entries.Where(e => e.EventId.Id == StoreUnreachableAtStartup).ShouldHaveSingleItem();
        unreachable.Level.ShouldBe(LogLevel.Critical);
        unreachable.Message.ShouldContain("docker compose up -d --wait");
        unreachable.Message.ShouldContain("http-inmemory");
        logs.Entries.ShouldNotContain(e => e.Message.Contains("not-for-the-log", StringComparison.Ordinal));
    }
}
