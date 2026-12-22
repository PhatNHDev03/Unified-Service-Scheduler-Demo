using System.Diagnostics;
using System.Diagnostics.Metrics;
using Keyloop.Scheduler.Application.Telemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Keyloop.Scheduler.Api.Extensions;

/// <summary>
/// Spec 006: attaches OpenTelemetry to the meter and activity source the use cases already emit on (the use cases
/// only know <c>System.Diagnostics</c>, so Application has no NuGet packages). Exporter: <c>Telemetry:Exporter</c> =
/// <c>console</c>, <c>otlp</c> (standard <c>OTEL_EXPORTER_OTLP_*</c> variables) or <c>none</c>. Not set (or blank):
/// <c>console</c> in Development only, otherwise <c>none</c>, so the JSON log lines on stdout stay clean in production.
/// </summary>
public static class TelemetryExtensions
{
    public const string ExporterSetting = "Telemetry:Exporter";

    /// <summary>The exporter to use: the configured value (trimmed, lower-case) or the environment default. Unknown values throw.</summary>
    public static string ResolveExporter(IConfiguration configuration, IHostEnvironment environment)
    {
        var configured = configuration[ExporterSetting];
        var exporter = string.IsNullOrWhiteSpace(configured)
            ? (environment.IsDevelopment() ? "console" : "none")
            : configured.Trim().ToLowerInvariant();

        if (exporter is not ("console" or "otlp" or "none"))
        {
            throw new InvalidOperationException(
                $"{ExporterSetting} must be console, otlp or none, but was '{configured!.Trim()}'.");
        }

        return exporter;
    }

    public static IServiceCollection AddSchedulerTelemetry(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var exporter = ResolveExporter(configuration, environment);

        // One meter from the factory (so it is disposed with the host) and one activity source, both named Keyloop.Scheduler.
        services.AddSingleton(sp => new SchedulerTelemetry(
            sp.GetRequiredService<IMeterFactory>().Create(SchedulerTelemetry.Name),
            new ActivitySource(SchedulerTelemetry.Name)));

        if (exporter == "none")
        {
            return services;
        }

        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService("keyloop-scheduler"))
            .WithTracing(tracing =>
            {
                tracing
                    .AddSource(SchedulerTelemetry.Name)
                    .AddSource("Npgsql") // database spans when PostgreSQL is used
                    .AddAspNetCoreInstrumentation();
                _ = exporter == "otlp" ? tracing.AddOtlpExporter() : tracing.AddConsoleExporter();
            })
            .WithMetrics(metrics =>
            {
                metrics
                    .AddMeter(SchedulerTelemetry.Name)
                    .AddAspNetCoreInstrumentation()
                    .AddRuntimeInstrumentation();
                _ = exporter == "otlp" ? metrics.AddOtlpExporter() : metrics.AddConsoleExporter();
            });

        return services;
    }
}
