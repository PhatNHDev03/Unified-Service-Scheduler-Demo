using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Keyloop.Scheduler.Application.Telemetry;

/// <summary>
/// The numbers and spans the use cases report (HLD §9, spec 006). Built only on <c>System.Diagnostics</c>, which is part of
/// .NET, so <c>Application</c> keeps 0 NuGet packages; OpenTelemetry is attached at the edge (Api) by meter/source name.
/// With no listener every call is a cheap no-op and can never change a result.
/// </summary>
public sealed class SchedulerTelemetry
{
    /// <summary>Name of both the <see cref="Meter"/> and the <see cref="ActivitySource"/>.</summary>
    public const string Name = "Keyloop.Scheduler";

    private readonly Counter<long> _attempts;
    private readonly Counter<long> _conflicts;
    private readonly Counter<long> _retries;
    private readonly Histogram<double> _bookingDuration;
    private readonly Histogram<double> _availabilityDuration;
    private readonly ActivitySource _source;

    public SchedulerTelemetry(Meter meter, ActivitySource source)
    {
        _source = source;
        _attempts = meter.CreateCounter<long>(
            "booking_attempts_total",
            description: "Booking requests by result: confirmed, replayed, conflict, invalid, error (unexpected exception), cancelled (caller went away).");
        _conflicts = meter.CreateCounter<long>(
            "booking_conflicts_total", description: "Races lost in the store, by violated constraint, or deadlock or lock_timeout.");
        _retries = meter.CreateCounter<long>(
            "booking_retries_total", description: "Booking attempts repeated after a lost race.");
        _bookingDuration = meter.CreateHistogram<double>(
            "booking_duration_seconds", unit: "s", description: "Time to handle a booking request.", advice: SecondBuckets());
        _availabilityDuration = meter.CreateHistogram<double>(
            "availability_duration_seconds", unit: "s", description: "Time to handle an availability request.", advice: SecondBuckets());
    }

    /// <summary>
    /// Bucket boundaries for durations in seconds. Without advice the default OpenTelemetry buckets (0, 5, 10, 25 ...) put every
    /// request under 5 s in one bucket and a p95 is meaningless. Advice is only a hint: an exporter or view may override it.
    /// </summary>
    private static InstrumentAdvice<double> SecondBuckets() => new()
    {
        HistogramBucketBoundaries = [0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5],
    };

    /// <summary>Starts the span for one booking transaction attempt (1-based). Null when nobody listens.</summary>
    public Activity? StartBookingAttempt(int attempt)
    {
        var activity = _source.StartActivity("booking.attempt");
        activity?.SetTag("attempt", attempt);
        return activity;
    }

    public void RecordBookingResult(string result, TimeSpan elapsed)
    {
        _attempts.Add(1, new KeyValuePair<string, object?>("result", result));
        _bookingDuration.Record(elapsed.TotalSeconds);
    }

    public void RecordConflict(string constraint) =>
        _conflicts.Add(1, new KeyValuePair<string, object?>("constraint", constraint));

    public void RecordRetry() => _retries.Add(1);

    public void RecordAvailability(TimeSpan elapsed) => _availabilityDuration.Record(elapsed.TotalSeconds);
}
