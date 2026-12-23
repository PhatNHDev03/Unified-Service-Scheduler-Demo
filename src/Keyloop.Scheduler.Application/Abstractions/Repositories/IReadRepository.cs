namespace Keyloop.Scheduler.Application.Abstractions.Repositories;

public interface IReadRepository<TEntity, in TId> where TEntity : class
{
    Task<TEntity?> GetByIdAsync(TId id, CancellationToken ct = default);

    Task<IReadOnlyList<TEntity>> ListAllAsync(CancellationToken ct = default);
}
