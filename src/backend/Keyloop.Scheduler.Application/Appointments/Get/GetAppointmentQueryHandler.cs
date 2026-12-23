using Keyloop.Scheduler.Application.Abstractions.Messaging;
using Keyloop.Scheduler.Application.Abstractions.Repositories;
using Keyloop.Scheduler.Domain.Errors;

namespace Keyloop.Scheduler.Application.Appointments;

public sealed class GetAppointmentQueryHandler : IQueryHandler<GetAppointmentQuery, AppointmentDto>
{
    private readonly IAppointmentRepository _appointments;

    public GetAppointmentQueryHandler(IAppointmentRepository appointments)
    {
        _appointments = appointments;
    }

    public async Task<Result<AppointmentDto>> HandleAsync(GetAppointmentQuery query, CancellationToken ct = default)
    {
        var appointment = await _appointments.GetByIdAsync(query.Id, ct);

        return appointment is null
            ? Result.Failure<AppointmentDto>(BookingErrors.AppointmentNotFound)
            : Result.Success(AppointmentDto.From(appointment));
    }
}
