using Keyloop.Scheduler.Application.Abstractions.Repositories;
using Keyloop.Scheduler.Domain.Common;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;

namespace Keyloop.Scheduler.Infrastructure.Mock;

public sealed class InMemoryServiceBayRepository : InMemoryRepositoryBase<ServiceBay, Guid>, IServiceBayRepository
{
    private readonly InMemorySchedulerStore _store;

    public InMemoryServiceBayRepository(InMemorySchedulerStore store)
    {
        _store = store;
    }

    // Mirrors the Phase 2 SQL: WHERE dealership_id = @d AND is_active AND bay_type = @t ORDER BY id.
    public Task<IReadOnlyList<ServiceBay>> ListActiveByTypeAsync(
        Guid dealershipId,
        BayType bayType,
        CancellationToken ct = default)
    {
        IReadOnlyList<ServiceBay> bays = Snapshot()
            .Where(b => b.DealershipId == dealershipId && b.IsActive && b.BayType == bayType)
            .OrderBy(b => b.Id, RfcUuidComparer.Instance)
            .ToList();
        return Task.FromResult(bays);
    }

    protected override IReadOnlyList<ServiceBay> Snapshot() => _store.SnapshotServiceBays();
}
