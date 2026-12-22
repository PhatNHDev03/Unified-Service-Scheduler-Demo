using System.Diagnostics;
using System.Diagnostics.Metrics;
using Keyloop.Scheduler.Application.Telemetry;

namespace Keyloop.Scheduler.Api.Tests.Fixtures;

/// <summary>
/// A private <see cref="Meter"/> and <see cref="ActivitySource"/> with listeners that record everything they emit.
/// Every probe has unique names, so tests running in parallel never see each other's numbers.
/// </summary>
public sealed class TelemetryProbe : IDisposable
{
    public sealed record Sample(string Instrument, double Value, IReadOnlyDictionary<string, object?> Tags);

    private readonly Meter _meter;
    private readonly ActivitySource _source;
    private readonly MeterListener _meterListener = new();
    private readonly ActivityListener _activityListener;
    private readonly List<Sample> _samples = [];
    private readonly List<Activity> _activities = [];
    private readonly object _lock = new();

    public TelemetryProbe()
    {
        var name = "test-" + Guid.NewGuid().ToString("N");
        _meter = new Meter(name);
        _source = new ActivitySource(name);
        Telemetry = new SchedulerTelemetry(_meter, _source);

        _meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (ReferenceEquals(instrument.Meter, _meter))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _meterListener.SetMeasurementEventCallback<long>((i, v, t, _) => Record(i.Name, v, t));
        _meterListener.SetMeasurementEventCallback<double>((i, v, t, _) => Record(i.Name, v, t));
        _meterListener.Start();

        _activityListener = new ActivityListener
        {
            ShouldListenTo = s => ReferenceEquals(s, _source),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a =>
            {
                lock (_lock)
                {
                    _activities.Add(a);
                }
            },
        };
        ActivitySource.AddActivityListener(_activityListener);
    }

    public SchedulerTelemetry Telemetry { get; }

    /// <summary>Sum of the recorded values of one instrument whose tags include every given pair.</summary>
    public double Sum(string instrument, params (string Key, object? Value)[] tags) => Matching(instrument, tags).Sum(s => s.Value);

    public int Count(string instrument, params (string Key, object? Value)[] tags) => Matching(instrument, tags).Count;

    public IReadOnlyList<Activity> Spans(string operationName = "booking.attempt")
    {
        lock (_lock)
        {
            return _activities.Where(a => a.OperationName == operationName).OrderBy(a => a.StartTimeUtc).ToList();
        }
    }

    public void Dispose()
    {
        _meterListener.Dispose();
        _activityListener.Dispose();
        _meter.Dispose();
        _source.Dispose();
    }

    private List<Sample> Matching(string instrument, (string Key, object? Value)[] tags)
    {
        lock (_lock)
        {
            return _samples
                .Where(s => s.Instrument == instrument
                            && tags.All(t => s.Tags.TryGetValue(t.Key, out var v) && Equals(v, t.Value)))
                .ToList();
        }
    }

    private void Record(string instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        var copy = tags.ToArray().ToDictionary(t => t.Key, t => t.Value);
        lock (_lock)
        {
            _samples.Add(new Sample(instrument, value, copy));
        }
    }
}
