using Keyloop.Scheduler.Domain.Errors;

namespace Keyloop.Scheduler.Application.Availability;

public static class AvailabilityErrors
{
    public static readonly DomainError DealershipNotFound =
        new("dealership_not_found", "The dealership does not exist.", ErrorKind.NotFound);

    public static readonly DomainError ServiceTypeNotFound =
        new("service_type_not_found", "The service type does not exist.", ErrorKind.NotFound);
}
