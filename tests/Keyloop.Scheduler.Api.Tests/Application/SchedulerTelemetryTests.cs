using System.Diagnostics;
using System.Diagnostics.Metrics;
using Keyloop.Scheduler.Application.Telemetry;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Application;

/// <summary>Spec 006: the shape of the instruments themselves (names, units, histogram bucket advice).</summary>
public sealed class SchedulerTelemetryTests
{
    private static readonly double[] SecondBuckets = [0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5];

    private static List<Instrument> PublishedInstruments()
    {
        using var meter = new Meter("test-" + Guid.NewGuid().ToString("N"));
        using var source = new ActivitySource(meter.Name);
        var published = new List<Instrument>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, _) =>
            {
                if (ReferenceEquals(instrument.Meter, meter))
                {
                    published.Add(instrument);
                }
            },
        };
        listener.Start();

        _ = new SchedulerTelemetry(meter, source);
        return published;
    }

    [Theory]
    [InlineData("booking_duration_seconds")]
    [InlineData("availability_duration_seconds")]
    public void Constructor_DurationHistograms_AdviseBucketsInSeconds(string name)
    {
        // Without advice the OpenTelemetry default buckets (0, 5, 10, 25 ...) put every request under 5 s in one bucket,
        // so a p95 computed in seconds would be meaningless.
        var histogram = PublishedInstruments().OfType<Histogram<double>>().Single(i => i.Name == name);

        histogram.Unit.ShouldBe("s");
        histogram.Advice.ShouldNotBeNull();
        histogram.Advice!.HistogramBucketBoundaries.ShouldBe(SecondBuckets);
    }

    [Fact]
    public void Constructor_CreatesTheFiveDocumentedInstruments()
    {
        PublishedInstruments().Select(i => i.Name).ShouldBe(
            [
                "booking_attempts_total",
                "booking_conflicts_total",
                "booking_retries_total",
                "booking_duration_seconds",
                "availability_duration_seconds",
            ],
            ignoreOrder: true);
    }
}
