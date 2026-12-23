using Keyloop.Scheduler.Domain.Errors;

namespace Keyloop.Scheduler.Application.Abstractions.Messaging;

/// <summary>A use case that changes state. Same shape as <see cref="IQueryHandler{TQuery,TResponse}"/>; the name tells the reader it writes.</summary>
public interface ICommandHandler<in TCommand, TResponse>
{
    Task<Result<TResponse>> HandleAsync(TCommand command, CancellationToken ct = default);
}
