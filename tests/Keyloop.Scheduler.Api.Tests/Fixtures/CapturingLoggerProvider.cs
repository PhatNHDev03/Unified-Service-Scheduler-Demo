using Microsoft.Extensions.Logging;

namespace Keyloop.Scheduler.Api.Tests.Fixtures;

/// <summary>Keeps every log entry (level, event, text and structured values) so tests can inspect what the app logged.</summary>
public sealed class CapturingLoggerProvider : ILoggerProvider
{
    public sealed record Entry(
        string Category, LogLevel Level, EventId EventId, string Message, IReadOnlyDictionary<string, object?> Values,
        Exception? Exception = null);

    private readonly List<Entry> _entries = [];
    private readonly object _lock = new();

    public IReadOnlyList<Entry> Entries
    {
        get
        {
            lock (_lock)
            {
                return [.. _entries];
            }
        }
    }

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, this);

    public void Dispose()
    {
    }

    private sealed class CapturingLogger(string category, CapturingLoggerProvider owner) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var values = state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? pairs.ToDictionary(p => p.Key, p => p.Value)
                : [];
            lock (owner._lock)
            {
                owner._entries.Add(new Entry(category, logLevel, eventId, formatter(state, exception), values, exception));
            }
        }
    }
}
