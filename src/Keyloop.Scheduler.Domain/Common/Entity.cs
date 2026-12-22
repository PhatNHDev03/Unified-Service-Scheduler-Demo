namespace Keyloop.Scheduler.Domain.Common;

public abstract class Entity<TId> where TId : notnull
{
    public TId Id { get; protected init; } = default!;
}
