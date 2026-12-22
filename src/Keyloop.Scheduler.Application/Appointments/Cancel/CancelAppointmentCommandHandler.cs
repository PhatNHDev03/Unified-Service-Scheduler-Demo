using Keyloop.Scheduler.Application.Abstractions;
using Keyloop.Scheduler.Application.Abstractions.Messaging;
using Keyloop.Scheduler.Application.Abstractions.Repositories;
using Keyloop.Scheduler.Domain.Errors;

namespace Keyloop.Scheduler.Application.Appointments;

/// <summary>
/// HLD §5.3. Unknown → 404. Already Cancelled → success (idempotent, checked first). Confirmed but started → 409.
/// Otherwise cancel with one conditional write; nothing else is needed because availability and the exclusion constraints
/// only look at Confirmed appointments (A10).
/// </summary>
public sealed class CancelAppointmentCommandHandler : ICommandHandler<CancelAppointmentCommand, AppointmentDto>
{
    private readonly IAppointmentRepository _appointments;
    private readonly IAppointmentWriter _writer;
    private readonly IClock _clock;

    public CancelAppointmentCommandHandler(IAppointmentRepository appointments, IAppointmentWriter writer, IClock clock)
    {
        _appointments = appointments;
        _writer = writer;
        _clock = clock;
    }

    public async Task<Result<AppointmentDto>> HandleAsync(CancelAppointmentCommand command, CancellationToken ct = default)
    {
        var appointment = await _appointments.GetByIdAsync(command.Id, ct);
        if (appointment is null)
        {
            return Result.Failure<AppointmentDto>(BookingErrors.AppointmentNotFound);
        }

        var now = _clock.UtcNow;
        if (appointment.Status == Domain.Enums.AppointmentStatus.Confirmed && appointment.HasStarted(now))
        {
            return Result.Failure<AppointmentDto>(BookingErrors.AppointmentAlreadyStarted);
        }

        var cancelled = appointment.Cancel(now); // returns the same instance when it was already cancelled
        if (!ReferenceEquals(cancelled, appointment))
        {
            await _writer.CancelAsync(cancelled, ct);
        }

        return Result.Success(AppointmentDto.From(cancelled));
    }
}
