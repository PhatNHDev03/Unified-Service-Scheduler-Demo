using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;

namespace Keyloop.Scheduler.Application.Abstractions.Repositories;

public interface IServiceBayRepository : IReadRepository<ServiceBay, Guid>
{
    /// <summary>Active bays of one dealership with the given bay type, ordered by id.</summary>
    Task<IReadOnlyList<ServiceBay>> ListActiveByTypeAsync(
        Guid dealershipId,
        BayType bayType,
        CancellationToken ct = default);
}
