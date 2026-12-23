using Keyloop.Scheduler.Application.Abstractions.Repositories;
using Keyloop.Scheduler.Domain.Entities;

namespace Keyloop.Scheduler.Infrastructure.Mock;

public sealed class InMemoryAppointmentWriter : IAppointmentWriter
{
    private readonly InMemorySchedulerStore _store;

    public InMemoryAppointmentWriter(InMemorySchedulerStore store)
    {
        _store = store;
    }

    public Task CancelAsync(Appointment cancelled, CancellationToken ct = default)
    {
        _store.TryCancelAppointment(cancelled);
        return Task.CompletedTask;
    }
}
