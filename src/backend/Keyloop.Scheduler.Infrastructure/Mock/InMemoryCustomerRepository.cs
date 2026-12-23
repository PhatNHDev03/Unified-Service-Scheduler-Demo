using Keyloop.Scheduler.Domain.Entities;

namespace Keyloop.Scheduler.Infrastructure.Mock;

public sealed class InMemoryCustomerRepository : InMemoryRepositoryBase<Customer, Guid>
{
    private readonly InMemorySchedulerStore _store;

    public InMemoryCustomerRepository(InMemorySchedulerStore store)
    {
        _store = store;
    }

    protected override IReadOnlyList<Customer> Snapshot() => _store.SnapshotCustomers();
}
