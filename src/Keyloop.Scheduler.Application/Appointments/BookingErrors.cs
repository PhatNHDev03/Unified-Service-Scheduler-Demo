using Keyloop.Scheduler.Application.Availability;
using Keyloop.Scheduler.Domain.Errors;

namespace Keyloop.Scheduler.Application.Appointments;

/// <summary>A slot that is taken; carries up to 3 free alternatives so the client can retry (HLD §5.1).</summary>
public sealed record SlotConflictError(string Code, string Message, IReadOnlyList<SlotDto> SuggestedSlots)
    : DomainError(Code, Message, ErrorKind.Conflict);

public static class BookingErrors
{
    public static readonly DomainError DealershipNotFound = AvailabilityErrors.DealershipNotFound;

    public static readonly DomainError ServiceTypeNotFound = AvailabilityErrors.ServiceTypeNotFound;

    public static readonly DomainError CustomerNotFound =
        new("customer_not_found", "The customer does not exist.", ErrorKind.NotFound);

    public static readonly DomainError VehicleNotFound =
        new("vehicle_not_found", "The vehicle does not exist.", ErrorKind.NotFound);

    public static readonly DomainError AppointmentNotFound =
        new("appointment_not_found", "The appointment does not exist.", ErrorKind.NotFound);

    public static readonly DomainError AppointmentAlreadyStarted =
        new("appointment_already_started", "The appointment has already started and can no longer be cancelled.", ErrorKind.Conflict);

    public static readonly DomainError InvalidIdempotencyKey =
        new("invalid_idempotency_key", "Idempotency-Key must be 1 to 128 characters with no leading or trailing spaces, sent once.");

    public static readonly DomainError IdempotencyKeyReused =
        new("idempotency_key_reused", "This Idempotency-Key was already used with a different request body.", ErrorKind.Unprocessable);

    public static readonly DomainError StartInPast =
        new("start_in_past", "The start time must be in the future.");

    public static readonly DomainError StartOutOfRange =
        new("start_out_of_range", "The start time is too far in the future to book.");

    public static readonly DomainError StartOffGrid =
        new("start_off_grid", "The start time must be on a 15-minute boundary in the dealership's time zone.");

    public static readonly DomainError OutsideOpeningHours =
        new("outside_opening_hours", "The appointment must start and finish within the dealership's opening hours.");

    public static readonly DomainError VehicleNotOwned =
        new("vehicle_not_owned", "The vehicle does not belong to the customer.");

    public static readonly DomainError DealershipInactive =
        new("dealership_inactive", "The dealership is not accepting appointments.");

    public static readonly DomainError VehicleAlreadyBooked =
        new("vehicle_already_booked", "The vehicle already has an appointment at that time.", ErrorKind.Conflict);

    public static SlotConflictError NoResourcesAvailable(IReadOnlyList<SlotDto> suggestedSlots) =>
        new("no_resources_available",
            "No qualified technician and matching bay are both free for the whole service duration.",
            suggestedSlots);

    public static SlotConflictError Contention(IReadOnlyList<SlotDto> suggestedSlots) =>
        new("booking_contention",
            "The slot was taken by concurrent requests; please choose another time.",
            suggestedSlots);
}
