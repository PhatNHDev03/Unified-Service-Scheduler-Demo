using Keyloop.Scheduler.Domain.Entities;

namespace Keyloop.Scheduler.Infrastructure.Mock;

public sealed class InMemoryServiceTypeRepository : InMemoryRepositoryBase<ServiceType, Guid>
{
    private readonly InMemorySchedulerStore _store;

    public InMemoryServiceTypeRepository(InMemorySchedulerStore store)
    {
        _store = store;
    }

    protected override IReadOnlyList<ServiceType> Snapshot() => _store.SnapshotServiceTypes();
}
