using Keyloop.Scheduler.Domain.Entities;

namespace Keyloop.Scheduler.Application.Abstractions.Repositories;

/// <summary>Write side for changes to an existing appointment (booking has its own transaction, <c>IBookingSession</c>).</summary>
public interface IAppointmentWriter
{
    /// <summary>
    /// Stores <paramref name="cancelled"/> over the Confirmed appointment with the same id. Conditional: when that row is
    /// not Confirmed any more (a concurrent cancel won) nothing changes, so it is safe to call twice.
    /// </summary>
    Task CancelAsync(Appointment cancelled, CancellationToken ct = default);
}
