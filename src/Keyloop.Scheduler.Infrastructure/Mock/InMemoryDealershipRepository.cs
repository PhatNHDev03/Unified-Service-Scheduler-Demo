using Keyloop.Scheduler.Application.Abstractions.Repositories;
using Keyloop.Scheduler.Domain.Common;
using Keyloop.Scheduler.Domain.Entities;

namespace Keyloop.Scheduler.Infrastructure.Mock;

public sealed class InMemoryDealershipRepository : InMemoryRepositoryBase<Dealership, Guid>, IDealershipRepository
{
    private readonly InMemorySchedulerStore _store;

    public InMemoryDealershipRepository(InMemorySchedulerStore store)
    {
        _store = store;
    }

    // Mirrors the Phase 2 SQL: WHERE (@isActive IS NULL OR is_active = @isActive)
    // AND (@afterId IS NULL OR id > @afterId) ORDER BY id ASC LIMIT @take.
    public Task<IReadOnlyList<Dealership>> ListPageAsync(
        int take,
        Guid? afterId,
        bool? isActive,
        CancellationToken ct = default)
    {
        IEnumerable<Dealership> query = Snapshot();

        if (isActive.HasValue)
        {
            query = query.Where(d => d.IsActive == isActive.Value);
        }

        if (afterId.HasValue)
        {
            query = query.Where(d => RfcUuidComparer.Instance.Compare(d.Id, afterId.Value) > 0);
        }

        IReadOnlyList<Dealership> page = query
            .OrderBy(d => d.Id, RfcUuidComparer.Instance)
            .Take(take)
            .ToList();
        return Task.FromResult(page);
    }

    protected override IReadOnlyList<Dealership> Snapshot() => _store.SnapshotDealerships();
}
