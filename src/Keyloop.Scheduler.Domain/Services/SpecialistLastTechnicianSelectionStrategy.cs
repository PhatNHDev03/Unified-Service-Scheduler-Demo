using Keyloop.Scheduler.Domain.Common;

namespace Keyloop.Scheduler.Domain.Services;

/// <summary>
/// Default rule (HLD §5.1 step 5, spec 011), applied to technicians who are already free and qualified:
/// <list type="number">
/// <item>fewest <c>Confirmed</c> appointments on the dealership-local day (fairness comes first);</item>
/// <item>then fewest skills held, so a General-only technician takes General work before a specialist does and the
/// specialist stays free for specialist work;</item>
/// <item>then lowest id (RFC UUID order), so the result is deterministic.</item>
/// </list>
/// The ordering is deterministic on purpose; concurrent requests that pick the same technician are
/// sorted out by the database constraint and the bounded retry loop.
/// </summary>
public sealed class SpecialistLastTechnicianSelectionStrategy : ITechnicianSelectionStrategy
{
    public Guid Choose(IReadOnlyCollection<TechnicianCandidate> candidates)
    {
        if (candidates.Count == 0)
        {
            throw new ArgumentException("At least one candidate is required.", nameof(candidates));
        }

        return candidates
            .OrderBy(c => c.ConfirmedCountOnLocalDay)
            .ThenBy(c => c.SkillCount)
            .ThenBy(c => c.TechnicianId, RfcUuidComparer.Instance)
            .First()
            .TechnicianId;
    }
}
