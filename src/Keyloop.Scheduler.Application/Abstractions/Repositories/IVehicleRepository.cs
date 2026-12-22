using Keyloop.Scheduler.Domain.Entities;

namespace Keyloop.Scheduler.Application.Abstractions.Repositories;

public interface IVehicleRepository : IReadRepository<Vehicle, Guid>
{
    /// <summary>Vehicles owned by the customer, ordered by id (RFC UUID order). Empty when there are none.</summary>
    Task<IReadOnlyList<Vehicle>> ListByCustomerAsync(Guid customerId, CancellationToken ct = default);
}
