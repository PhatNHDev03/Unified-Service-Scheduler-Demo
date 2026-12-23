using Keyloop.Scheduler.Application.Abstractions.Messaging;
using Keyloop.Scheduler.Application.Abstractions.Repositories;
using Keyloop.Scheduler.Domain.Common;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Errors;

namespace Keyloop.Scheduler.Application.Lookups;

public sealed class ListServiceTypesQueryHandler
    : IQueryHandler<ListServiceTypesQuery, IReadOnlyList<ServiceTypeDto>>
{
    private readonly IReadRepository<ServiceType, Guid> _serviceTypes;

    public ListServiceTypesQueryHandler(IReadRepository<ServiceType, Guid> serviceTypes)
    {
        _serviceTypes = serviceTypes;
    }

    public async Task<Result<IReadOnlyList<ServiceTypeDto>>> HandleAsync(
        ListServiceTypesQuery query,
        CancellationToken ct = default)
    {
        var all = await _serviceTypes.ListAllAsync(ct);

        IReadOnlyList<ServiceTypeDto> items = all
            .OrderBy(t => t.Id, RfcUuidComparer.Instance)
            .Select(t => new ServiceTypeDto(t.Id, t.Name, t.DurationMinutes, t.RequiredBayType))
            .ToList();

        return Result.Success(items);
    }
}
