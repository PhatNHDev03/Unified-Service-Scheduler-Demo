using Keyloop.Scheduler.Application.Abstractions.Messaging;
using Keyloop.Scheduler.Application.Appointments;
using Keyloop.Scheduler.Application.Availability;
using Keyloop.Scheduler.Application.Common.Pagination;
using Keyloop.Scheduler.Application.Lookups;
using Keyloop.Scheduler.Domain.Services;

namespace Keyloop.Scheduler.Api.Extensions;

public static class ApplicationServiceCollectionExtensions
{
    public static IServiceCollection AddApplicationServices(this IServiceCollection services)
    {
        services.AddSingleton<ITechnicianSelectionStrategy, SpecialistLastTechnicianSelectionStrategy>();
        services.AddScoped<AvailabilitySearcher>();

        services.AddScoped<
            IQueryHandler<ListDealershipsQuery, CursorPagedResult<DealershipDto>>,
            ListDealershipsQueryHandler>();
        services.AddScoped<
            IQueryHandler<ListServiceTypesQuery, IReadOnlyList<ServiceTypeDto>>,
            ListServiceTypesQueryHandler>();
        services.AddScoped<
            IQueryHandler<ListCustomerVehiclesQuery, IReadOnlyList<VehicleDto>>,
            ListCustomerVehiclesQueryHandler>();
        services.AddScoped<
            IQueryHandler<GetAvailabilityQuery, AvailabilityDto>,
            GetAvailabilityQueryHandler>();
        services.AddScoped<
            ICommandHandler<BookAppointmentCommand, AppointmentDto>,
            BookAppointmentCommandHandler>();
        services.AddScoped<
            IQueryHandler<GetAppointmentQuery, AppointmentDto>,
            GetAppointmentQueryHandler>();
        services.AddScoped<
            ICommandHandler<CancelAppointmentCommand, AppointmentDto>,
            CancelAppointmentCommandHandler>();
        return services;
    }
}
