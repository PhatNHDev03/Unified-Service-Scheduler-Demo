using Keyloop.Scheduler.Application.Abstractions;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Infrastructure.Mock;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Keyloop.Scheduler.Api.Tests.Fixtures;

/// <summary>Boots the API with its own isolated <see cref="InMemorySchedulerStore"/> (and optionally a fixed clock) per test scenario.</summary>
public sealed class SchedulerApiFactory : WebApplicationFactory<Program>
{
    private readonly InMemorySchedulerStore? _store;

    /// <summary>Uses the deterministic seed catalog.</summary>
    public SchedulerApiFactory()
    {
    }

    public SchedulerApiFactory(IEnumerable<Dealership> dealerships)
        : this(new InMemorySchedulerStore(dealerships))
    {
    }

    public SchedulerApiFactory(InMemorySchedulerStore store)
    {
        _store = store;
    }

    /// <summary>When set, the API runs on this PostgreSQL database instead of the in-memory store.</summary>
    public string? ConnectionString { get; init; }

    /// <summary>Value of <c>Telemetry:Exporter</c>. Tests use <c>none</c> so nothing is printed; a test of the wiring may pick another.</summary>
    public string TelemetryExporter { get; init; } = "none";

    /// <summary>When set, the HTTPS redirect knows its target port, so plain-HTTP requests really get redirected (as in production).</summary>
    public int? HttpsPort { get; init; }

    /// <summary>When set, replaces the system clock so "now" is deterministic.</summary>
    public IClock? Clock { get; init; }

    /// <summary>When set, the host runs in this environment; otherwise in <c>Development</c>, the WebApplicationFactory default.</summary>
    public string? Environment { get; init; }

    /// <summary>Extra services for one test, such as a failing readiness check.</summary>
    public Action<IServiceCollection>? ConfigureTestServices { get; init; }

    /// <summary>Extra logging providers for one test, such as a capturing one.</summary>
    public Action<ILoggingBuilder>? ConfigureLogging { get; init; }

    /// <summary>Folder served as the web root. By default an empty one, so no test depends on a local UI build.</summary>
    public string? WebRoot { get; init; }

    /// <summary>Value of <c>Demo:Ui</c>; when null the environment's default applies.</summary>
    public bool? DemoUi { get; init; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Always set: a connection string left in the shell or in a launch profile must not move a test off its store.
        builder.UseSetting("ConnectionStrings:Scheduler", ConnectionString ?? string.Empty);

        if (Environment is not null)
        {
            builder.UseEnvironment(Environment);
        }

        builder.UseWebRoot(WebRoot ?? Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "empty-web-root")).FullName);

        if (DemoUi is { } demoUi)
        {
            builder.UseSetting("Demo:Ui", demoUi ? "true" : "false");
        }

        // Tests export nothing by default: the console exporter would only print noise.
        builder.UseSetting("Telemetry:Exporter", TelemetryExporter);

        if (HttpsPort is { } httpsPort)
        {
            builder.UseSetting("HTTPS_PORT", httpsPort.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (ConfigureLogging is not null)
        {
            builder.ConfigureLogging(ConfigureLogging);
        }

        builder.ConfigureServices(services =>
        {
            if (_store is not null)
            {
                services.RemoveAll<InMemorySchedulerStore>();
                services.AddSingleton(_store);
            }

            ConfigureTestServices?.Invoke(services);

            if (Clock is not null)
            {
                services.RemoveAll<IClock>();
                services.AddSingleton(Clock);
            }
        });
    }
}
