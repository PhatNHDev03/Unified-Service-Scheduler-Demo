using Keyloop.Scheduler.Application.Abstractions.Repositories;
using Keyloop.Scheduler.Domain.Common;
using Keyloop.Scheduler.Domain.Entities;

namespace Keyloop.Scheduler.Infrastructure.Mock;

public sealed class InMemoryVehicleRepository : InMemoryRepositoryBase<Vehicle, Guid>, IVehicleRepository
{
    private readonly InMemorySchedulerStore _store;

    public InMemoryVehicleRepository(InMemorySchedulerStore store)
    {
        _store = store;
    }

    // Mirrors the Phase 2 SQL: WHERE customer_id = @customerId ORDER BY id.
    public Task<IReadOnlyList<Vehicle>> ListByCustomerAsync(Guid customerId, CancellationToken ct = default)
    {
        IReadOnlyList<Vehicle> vehicles = Snapshot()
            .Where(v => v.CustomerId == customerId)
            .OrderBy(v => v.Id, RfcUuidComparer.Instance)
            .ToList();
        return Task.FromResult(vehicles);
    }

    protected override IReadOnlyList<Vehicle> Snapshot() => _store.SnapshotVehicles();
}
