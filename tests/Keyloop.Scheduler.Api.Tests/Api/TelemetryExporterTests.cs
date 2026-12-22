using Keyloop.Scheduler.Api.Extensions;
using Keyloop.Scheduler.Application.Telemetry;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Api;

/// <summary>Spec 006, export: <c>Telemetry:Exporter</c> defaults, validation, and that every valid value builds.</summary>
public sealed class TelemetryExporterTests
{
    private sealed class FakeEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "test";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    private static IConfiguration Config(string? exporter) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(exporter is null
                ? []
                : new Dictionary<string, string?> { [TelemetryExtensions.ExporterSetting] = exporter })
            .Build();

    [Theory]
    [InlineData("Development", "console")]
    [InlineData("Production", "none")]
    [InlineData("Staging", "none")]
    public void ResolveExporter_NotConfigured_IsConsoleOnlyInDevelopment(string environment, string expected) =>
        TelemetryExtensions.ResolveExporter(Config(null), new FakeEnvironment(environment)).ShouldBe(expected);

    [Theory]
    [InlineData("", "Development", "console")]
    [InlineData("   ", "Development", "console")]
    [InlineData("", "Production", "none")]
    [InlineData("   ", "Production", "none")]
    public void ResolveExporter_BlankValue_MeansTheDefault(string value, string environment, string expected) =>
        TelemetryExtensions.ResolveExporter(Config(value), new FakeEnvironment(environment)).ShouldBe(expected);

    [Theory]
    [InlineData("console", "Production", "console")]
    [InlineData("otlp", "Development", "otlp")]
    [InlineData("none", "Development", "none")]
    [InlineData("  OTLP ", "Production", "otlp")]
    [InlineData("Console", "Production", "console")]
    public void ResolveExporter_ExplicitValue_WinsOverTheEnvironmentDefault(string value, string environment, string expected) =>
        TelemetryExtensions.ResolveExporter(Config(value), new FakeEnvironment(environment)).ShouldBe(expected);

    [Theory]
    [InlineData("jaeger")]
    [InlineData("consol")]
    [InlineData("true")]
    public void ResolveExporter_UnknownValue_FailsFastNamingTheSettingAndTheValue(string value)
    {
        var failure = Should.Throw<InvalidOperationException>(
            () => TelemetryExtensions.ResolveExporter(Config(value), new FakeEnvironment("Production")));

        failure.Message.ShouldContain(TelemetryExtensions.ExporterSetting);
        failure.Message.ShouldContain(value);
        failure.Message.ShouldContain("console, otlp or none");
    }

    [Theory]
    [InlineData("console")]
    [InlineData("otlp")]
    [InlineData("none")]
    [InlineData("")]
    public void AddSchedulerTelemetry_EachValidValue_BuildsAProviderThatResolvesTheTelemetry(string exporter)
    {
        var services = new ServiceCollection();
        services.AddMetrics();
        services.AddSchedulerTelemetry(Config(exporter), new FakeEnvironment("Production"));

        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<SchedulerTelemetry>().ShouldNotBeNull();
        if (exporter is "console" or "otlp")
        {
            provider.GetRequiredService<TracerProvider>().ShouldNotBeNull();
            provider.GetRequiredService<MeterProvider>().ShouldNotBeNull();
        }
        else
        {
            provider.GetService<TracerProvider>().ShouldBeNull();
        }
    }

    [Fact]
    public void AddSchedulerTelemetry_UnknownExporter_FailsAtStartupWithAClearMessage()
    {
        var services = new ServiceCollection();

        var failure = Should.Throw<InvalidOperationException>(
            () => services.AddSchedulerTelemetry(Config("zipkin"), new FakeEnvironment("Development")));

        failure.Message.ShouldContain("zipkin");
    }
}
