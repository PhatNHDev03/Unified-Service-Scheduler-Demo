using Keyloop.Scheduler.Application.Abstractions.Repositories;
using Keyloop.Scheduler.Domain.Common;
using Keyloop.Scheduler.Domain.Entities;

namespace Keyloop.Scheduler.Infrastructure.Mock;

public sealed class InMemoryTechnicianRepository : InMemoryRepositoryBase<Technician, Guid>, ITechnicianRepository
{
    private readonly InMemorySchedulerStore _store;

    public InMemoryTechnicianRepository(InMemorySchedulerStore store)
    {
        _store = store;
    }

    // Mirrors the Phase 2 SQL: WHERE dealership_id = @d AND is_active AND skill = @s ORDER BY id.
    public Task<IReadOnlyList<Technician>> ListActiveBySkillAsync(
        Guid dealershipId,
        Guid skillId,
        CancellationToken ct = default)
    {
        IReadOnlyList<Technician> technicians = Snapshot()
            .Where(t => t.DealershipId == dealershipId && t.IsActive && t.HasSkill(skillId))
            .OrderBy(t => t.Id, RfcUuidComparer.Instance)
            .ToList();
        return Task.FromResult(technicians);
    }

    protected override IReadOnlyList<Technician> Snapshot() => _store.SnapshotTechnicians();
}
