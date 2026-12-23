namespace Keyloop.Scheduler.Domain.ValueObjects;

/// <summary>
/// Half-open UTC interval <c>[Start, End)</c>: a slot ending at 10:00 does not conflict with one starting at 10:00.
/// A class (not a struct) so <c>default</c> cannot produce an invalid slot.
/// </summary>
public sealed record TimeSlot
{
    public TimeSlot(DateTimeOffset start, DateTimeOffset end)
    {
        var startUtc = start.ToUniversalTime();
        var endUtc = end.ToUniversalTime();
        if (endUtc <= startUtc)
        {
            throw new ArgumentException("End must be later than Start.", nameof(end));
        }

        Start = startUtc;
        End = endUtc;
    }

    public DateTimeOffset Start { get; }

    public DateTimeOffset End { get; }

    public bool Overlaps(TimeSlot other) => Start < other.End && End > other.Start;
}
