using System.Text.Json.Serialization;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;

namespace Keyloop.Scheduler.Application.Appointments;

public sealed record BookAppointmentCommand(
    Guid DealershipId,
    Guid CustomerId,
    Guid VehicleId,
    Guid ServiceTypeId,
    DateTimeOffset StartUtc,
    string? IdempotencyKey = null);

public sealed record AppointmentDto(
    Guid Id,
    Guid DealershipId,
    Guid CustomerId,
    Guid VehicleId,
    Guid ServiceTypeId,
    Guid TechnicianId,
    Guid ServiceBayId,
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    AppointmentStatus Status,
    DateTimeOffset CreatedAtUtc)
{
    /// <summary>
    /// True when this answer replays an earlier request with the same <c>Idempotency-Key</c> (spec 005), false for a new booking.
    /// Not part of the stored response: it describes this answer, not the appointment.
    /// </summary>
    [JsonIgnore]
    public bool Replayed { get; init; }

    public static AppointmentDto From(Appointment a) =>
        new(
            a.Id,
            a.DealershipId,
            a.CustomerId,
            a.VehicleId,
            a.ServiceTypeId,
            a.TechnicianId,
            a.ServiceBayId,
            a.Slot.Start,
            a.Slot.End,
            a.Status,
            a.CreatedAtUtc);
}
