using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using Keyloop.Scheduler.Api.Tests.Fixtures;
using Keyloop.Scheduler.Application.Telemetry;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Shouldly;
using static Keyloop.Scheduler.Api.Tests.Fixtures.ApiTestHelpers;

namespace Keyloop.Scheduler.Api.Tests.Api;

/// <summary>
/// Spec 006: the real dependency-injection wiring, not a hand-made <see cref="SchedulerTelemetry"/>. A booking made over
/// HTTP must show up on the meter and activity source named <c>Keyloop.Scheduler</c>, which is what an exporter listens to.
/// </summary>
public sealed class TelemetryWiringTests
{
    [Fact]
    public async Task Booking_ThroughTheRealHost_ReportsOnTheMeterAndSourceNamedKeyloopScheduler()
    {
        // "console" is a real exporter (not "none"): its providers are the ones that subscribe to the meter and the source.
        using var factory = new SchedulerApiFactory { Clock = new FixedClock(Now), TelemetryExporter = "console" };
        using var client = factory.CreateClient();
        var meterFactory = factory.Services.GetRequiredService<IMeterFactory>();

        var confirmed = 0L;
        var durationSamples = 0;
        var spans = new List<string>();
        using var meterListener = new MeterListener
        {
            // Meter.Scope is the factory that created it, so this host's numbers are not mixed up with another test host's.
            InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == "Keyloop.Scheduler" && ReferenceEquals(instrument.Meter.Scope, meterFactory))
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            },
        };
        meterListener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            if (instrument.Name == "booking_attempts_total" && tags.ToArray().Any(t => t is { Key: "result", Value: "confirmed" }))
            {
                Interlocked.Add(ref confirmed, value);
            }
        });
        meterListener.SetMeasurementEventCallback<double>((instrument, _, _, _) =>
        {
            if (instrument.Name == "booking_duration_seconds")
            {
                Interlocked.Increment(ref durationSamples);
            }
        });
        meterListener.Start();

        using var activityListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Keyloop.Scheduler",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                lock (spans)
                {
                    spans.Add(activity.OperationName);
                }
            },
        };
        ActivitySource.AddActivityListener(activityListener);

        using var response = await PostBooking(client, Saigon, Customer1, Camry, OilChange, Utc(2));

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        Interlocked.Read(ref confirmed).ShouldBe(1);
        durationSamples.ShouldBe(1);
        lock (spans)
        {
            spans.ShouldContain("booking.attempt");
        }
    }

    [Fact]
    public void Host_WithARealExporter_RegistersTheOpenTelemetryProviders()
    {
        using var factory = new SchedulerApiFactory { TelemetryExporter = "console" };

        factory.Services.GetRequiredService<TracerProvider>().ShouldNotBeNull();
        factory.Services.GetRequiredService<MeterProvider>().ShouldNotBeNull();
        factory.Services.GetRequiredService<SchedulerTelemetry>().ShouldNotBeNull();
    }

    [Fact]
    public void Host_WithExporterNone_RegistersNoProvidersButStillHasTheTelemetryObject()
    {
        using var factory = new SchedulerApiFactory { TelemetryExporter = "none" };

        factory.Services.GetService<TracerProvider>().ShouldBeNull();
        factory.Services.GetRequiredService<SchedulerTelemetry>().ShouldNotBeNull();
    }

    [Fact]
    public void Configuration_EntityFrameworkCoreLogsOnlyWarningsAndAbove()
    {
        // EF Core logs every SQL command at Information; those lines would bury the JSON booking events (spec 006).
        using var factory = new SchedulerApiFactory();

        factory.Services.GetRequiredService<IConfiguration>()["Logging:LogLevel:Microsoft.EntityFrameworkCore"]
            .ShouldBe("Warning");
    }
}
