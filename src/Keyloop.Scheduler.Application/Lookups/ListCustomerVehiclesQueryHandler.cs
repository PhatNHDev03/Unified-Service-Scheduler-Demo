using Keyloop.Scheduler.Application.Abstractions.Messaging;
using Keyloop.Scheduler.Application.Abstractions.Repositories;
using Keyloop.Scheduler.Application.Appointments;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Errors;

namespace Keyloop.Scheduler.Application.Lookups;

/// <summary>HLD §7: an unknown customer is <c>customer_not_found</c> (404); a customer without vehicles is an empty list.</summary>
public sealed class ListCustomerVehiclesQueryHandler
    : IQueryHandler<ListCustomerVehiclesQuery, IReadOnlyList<VehicleDto>>
{
    private readonly IReadRepository<Customer, Guid> _customers;
    private readonly IVehicleRepository _vehicles;

    public ListCustomerVehiclesQueryHandler(IReadRepository<Customer, Guid> customers, IVehicleRepository vehicles)
    {
        _customers = customers;
        _vehicles = vehicles;
    }

    public async Task<Result<IReadOnlyList<VehicleDto>>> HandleAsync(
        ListCustomerVehiclesQuery query,
        CancellationToken ct = default)
    {
        if (await _customers.GetByIdAsync(query.CustomerId, ct) is null)
        {
            return Result.Failure<IReadOnlyList<VehicleDto>>(BookingErrors.CustomerNotFound);
        }

        var vehicles = await _vehicles.ListByCustomerAsync(query.CustomerId, ct);

        IReadOnlyList<VehicleDto> items = vehicles
            .Select(v => new VehicleDto(v.Id, v.Vin, v.Make, v.Model, v.Year))
            .ToList();

        return Result.Success(items);
    }
}
