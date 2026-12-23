using Keyloop.Scheduler.Domain.Entities;

namespace Keyloop.Scheduler.Application.Abstractions.Repositories;

public interface IDealershipRepository : IReadRepository<Dealership, Guid>
{
    Task<IReadOnlyList<Dealership>> ListPageAsync(
        int take,
        Guid? afterId,
        bool? isActive,
        CancellationToken ct = default);
}
