namespace Keyloop.Scheduler.Application.Lookups;

public sealed record ListCustomerVehiclesQuery(Guid CustomerId);

public sealed record VehicleDto(Guid Id, string Vin, string Make, string Model, int Year);
