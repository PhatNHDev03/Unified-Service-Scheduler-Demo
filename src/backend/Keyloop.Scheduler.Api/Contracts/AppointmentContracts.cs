using System.ComponentModel.DataAnnotations;
using Keyloop.Scheduler.Application.Appointments;

namespace Keyloop.Scheduler.Api.Contracts;

/// <param name="DealershipId">Dealership that will do the work.</param>
/// <param name="CustomerId">Customer who owns the vehicle.</param>
/// <param name="VehicleId">Vehicle to service; it must belong to the customer.</param>
/// <param name="ServiceTypeId">Service to perform; decides the duration, the skill and the bay type.</param>
/// <param name="StartUtc">UTC instant with an explicit designator, for example <c>2027-01-12T02:00:00Z</c>.</param>
public sealed record BookAppointmentRequest(
    [Required(ErrorMessage = "dealershipId is required.")] Guid? DealershipId,
    [Required(ErrorMessage = "customerId is required.")] Guid? CustomerId,
    [Required(ErrorMessage = "vehicleId is required.")] Guid? VehicleId,
    [Required(ErrorMessage = "serviceTypeId is required.")] Guid? ServiceTypeId,
    [Required(ErrorMessage = "startUtc is required.")] [UtcInstant] string? StartUtc);

/// <summary>UTC instants are <see cref="DateTime"/> (Kind=Utc) so JSON ends with "Z"; precision is cut to milliseconds.</summary>
public sealed record AppointmentResponse(
    Guid Id,
    Guid DealershipId,
    Guid CustomerId,
    Guid VehicleId,
    Guid ServiceTypeId,
    Guid TechnicianId,
    Guid ServiceBayId,
    DateTime StartUtc,
    DateTime EndUtc,
    string Status,
    DateTime CreatedAtUtc)
{
    public static AppointmentResponse FromDto(AppointmentDto dto) =>
        new(
            dto.Id,
            dto.DealershipId,
            dto.CustomerId,
            dto.VehicleId,
            dto.ServiceTypeId,
            dto.TechnicianId,
            dto.ServiceBayId,
            ToMilliseconds(dto.StartUtc),
            ToMilliseconds(dto.EndUtc),
            dto.Status.ToString(),
            ToMilliseconds(dto.CreatedAtUtc));

    // Every instant in a response has at most millisecond precision (QA-L9): the clock's 100 ns ticks would otherwise show up
    // as seven decimals on createdAtUtc only, and the value would differ between the in-memory store and PostgreSQL (microseconds).
    private static DateTime ToMilliseconds(DateTimeOffset instant)
    {
        var utc = instant.UtcDateTime;
        return utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerMillisecond));
    }
}
