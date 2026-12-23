using Keyloop.Scheduler.Application.Abstractions.Repositories;
using Keyloop.Scheduler.Domain.Common;

namespace Keyloop.Scheduler.Infrastructure.Mock;

public abstract class InMemoryRepositoryBase<TEntity, TId> : IReadRepository<TEntity, TId>
    where TEntity : Entity<TId>
    where TId : notnull
{
    public Task<TEntity?> GetByIdAsync(TId id, CancellationToken ct = default) =>
        Task.FromResult(Snapshot().FirstOrDefault(e => EqualityComparer<TId>.Default.Equals(e.Id, id)));

    public Task<IReadOnlyList<TEntity>> ListAllAsync(CancellationToken ct = default) =>
        Task.FromResult(Snapshot());

    protected abstract IReadOnlyList<TEntity> Snapshot();
}
