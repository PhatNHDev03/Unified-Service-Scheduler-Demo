using Keyloop.Scheduler.Domain.Errors;

namespace Keyloop.Scheduler.Application.Abstractions.Messaging;

public interface IQueryHandler<in TQuery, TResponse>
{
    Task<Result<TResponse>> HandleAsync(TQuery query, CancellationToken ct = default);
}
