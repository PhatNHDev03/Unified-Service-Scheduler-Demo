namespace Keyloop.Scheduler.Domain.Services;

/// <summary>Decides which free technician gets the job. Pure: no I/O, so the rule can change without touching storage code.</summary>
public interface ITechnicianSelectionStrategy
{
    /// <exception cref="ArgumentException">No candidates were given.</exception>
    Guid Choose(IReadOnlyCollection<TechnicianCandidate> candidates);
}
