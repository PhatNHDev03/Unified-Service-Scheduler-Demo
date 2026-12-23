using System.Diagnostics;
using System.Text.Json;
using Keyloop.Scheduler.Application.Abstractions;
using Keyloop.Scheduler.Application.Abstractions.Booking;
using Keyloop.Scheduler.Application.Abstractions.Messaging;
using Keyloop.Scheduler.Application.Abstractions.Repositories;
using Keyloop.Scheduler.Application.Availability;
using Keyloop.Scheduler.Application.Common;
using Keyloop.Scheduler.Application.Telemetry;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Keyloop.Scheduler.Domain.Errors;
using Keyloop.Scheduler.Domain.Services;
using Keyloop.Scheduler.Domain.ValueObjects;

namespace Keyloop.Scheduler.Application.Appointments;

/// <summary>
/// HLD §5.1. Validate (404 then 400), then up to <see cref="MaxAttempts"/> transactions: find free resources, choose,
/// insert, commit. The database constraint is the guarantee; the checks here only give friendly errors and pick candidates.
/// </summary>
public sealed class BookAppointmentCommandHandler : ICommandHandler<BookAppointmentCommand, AppointmentDto>
{
    public const int MaxAttempts = 3;

    private const int MaxSuggestions = 3;
    private const int MaxIdempotencyKeyLength = 128;
    private static readonly TimeSpan IdempotencyTtl = TimeSpan.FromHours(24);

    private readonly IReadRepository<Dealership, Guid> _dealerships;
    private readonly IReadRepository<Customer, Guid> _customers;
    private readonly IVehicleRepository _vehicles;
    private readonly IReadRepository<ServiceType, Guid> _serviceTypes;
    private readonly IBookingSessionFactory _sessions;
    private readonly AvailabilitySearcher _searcher;
    private readonly ITechnicianSelectionStrategy _strategy;
    private readonly IClock _clock;
    private readonly SchedulerTelemetry _telemetry;

    public BookAppointmentCommandHandler(
        IReadRepository<Dealership, Guid> dealerships,
        IReadRepository<Customer, Guid> customers,
        IVehicleRepository vehicles,
        IReadRepository<ServiceType, Guid> serviceTypes,
        IBookingSessionFactory sessions,
        AvailabilitySearcher searcher,
        ITechnicianSelectionStrategy strategy,
        IClock clock,
        SchedulerTelemetry telemetry)
    {
        _dealerships = dealerships;
        _customers = customers;
        _vehicles = vehicles;
        _serviceTypes = serviceTypes;
        _sessions = sessions;
        _searcher = searcher;
        _strategy = strategy;
        _clock = clock;
        _telemetry = telemetry;
    }

    public async Task<Result<AppointmentDto>> HandleAsync(BookAppointmentCommand command, CancellationToken ct = default)
    {
        // Spec 006: every request ends in exactly one booking_attempts_total{result} and one booking_duration_seconds.
        var started = Stopwatch.GetTimestamp();
        var outcome = new Outcome();
        var label = "error"; // stays "error" when an unexpected exception leaves BookAsync

        try
        {
            var result = await BookAsync(command, outcome, ct);
            label = result.IsSuccess
                ? (outcome.Replayed ? "replayed" : "confirmed")
                : result.Error!.Kind == ErrorKind.Conflict ? "conflict" : "invalid";
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            label = "cancelled"; // the caller went away: not a failure of the service
            throw;
        }
        finally
        {
            _telemetry.RecordBookingResult(label, Stopwatch.GetElapsedTime(started));
        }
    }

    private sealed class Outcome
    {
        public bool Replayed { get; set; }
    }

    private async Task<Result<AppointmentDto>> BookAsync(BookAppointmentCommand command, Outcome outcome, CancellationToken ct)
    {
        var key = command.IdempotencyKey;
        if (key is not null && (key.Length is 0 or > MaxIdempotencyKeyLength || key.Trim() != key))
        {
            return Result.Failure<AppointmentDto>(BookingErrors.InvalidIdempotencyKey);
        }

        var dealership = await _dealerships.GetByIdAsync(command.DealershipId, ct);
        if (dealership is null)
        {
            return Result.Failure<AppointmentDto>(BookingErrors.DealershipNotFound);
        }

        if (await _customers.GetByIdAsync(command.CustomerId, ct) is null)
        {
            return Result.Failure<AppointmentDto>(BookingErrors.CustomerNotFound);
        }

        var vehicle = await _vehicles.GetByIdAsync(command.VehicleId, ct);
        if (vehicle is null)
        {
            return Result.Failure<AppointmentDto>(BookingErrors.VehicleNotFound);
        }

        var serviceType = await _serviceTypes.GetByIdAsync(command.ServiceTypeId, ct);
        if (serviceType is null)
        {
            return Result.Failure<AppointmentDto>(BookingErrors.ServiceTypeNotFound);
        }

        var start = command.StartUtc.ToUniversalTime();
        if (start >= BookingLimits.MaxStartUtc)
        {
            // Also keeps the local-day maths below away from the DateOnly limits (a start near year 9999 used to throw).
            return Result.Failure<AppointmentDto>(BookingErrors.StartOutOfRange);
        }

        if (start <= _clock.UtcNow)
        {
            return Result.Failure<AppointmentDto>(BookingErrors.StartInPast);
        }

        if (!DealershipCalendar.IsOnGrid(dealership, start))
        {
            return Result.Failure<AppointmentDto>(BookingErrors.StartOffGrid);
        }

        var slot = new TimeSlot(start, start.AddMinutes(serviceType.DurationMinutes));
        var localDate = DealershipCalendar.LocalDate(dealership, start);
        var openingWindow = DealershipCalendar.OpeningWindow(dealership, localDate);
        // A null window means the dealership is closed that whole day (clock-change gap): the same answer as outside hours.
        if (openingWindow is null || slot.Start < openingWindow.Start || slot.End > openingWindow.End)
        {
            return Result.Failure<AppointmentDto>(BookingErrors.OutsideOpeningHours);
        }

        if (vehicle.CustomerId != command.CustomerId)
        {
            return Result.Failure<AppointmentDto>(BookingErrors.VehicleNotOwned);
        }

        if (!dealership.IsActive)
        {
            return Result.Failure<AppointmentDto>(BookingErrors.DealershipInactive);
        }

        var localDay = DealershipCalendar.LocalDayRange(dealership, localDate);
        var requestHash = key is null ? null : BookingRequestHash.Compute(command);
        var noResources = false;

        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            using var span = _telemetry.StartBookingAttempt(attempt);
            await using var session = await _sessions.BeginAsync(ct);

            try
            {
                if (key is not null)
                {
                    // Claim first (HLD §6.2): a replay must be answered before the vehicle looks busy with its own appointment.
                    var claim = await session.ClaimIdempotencyKeyAsync(
                        command.CustomerId, key, requestHash!, _clock.UtcNow, IdempotencyTtl, ct);

                    if (claim.Outcome == IdempotencyOutcome.PayloadMismatch)
                    {
                        return Result.Failure<AppointmentDto>(BookingErrors.IdempotencyKeyReused);
                    }

                    if (claim.Outcome == IdempotencyOutcome.Replay)
                    {
                        return Replay(claim, outcome);
                    }
                }

                if (await session.IsVehicleBusyAsync(vehicle.Id, slot, ct))
                {
                    // The busy vehicle may be a duplicate of this very request that committed after our claim: ask again.
                    if (key is not null && await RecheckAsync(session, command, key, requestHash!, outcome, ct) is { } answered)
                    {
                        return answered;
                    }

                    return Result.Failure<AppointmentDto>(BookingErrors.VehicleAlreadyBooked);
                }

                var technicians = await session.ListFreeTechniciansAsync(
                    dealership.Id, serviceType.RequiredSkillId, slot, localDay, ct);
                var bayIds = await session.ListFreeBayIdsAsync(dealership.Id, serviceType.RequiredBayType, slot, ct);

                if (technicians.Count == 0 || bayIds.Count == 0)
                {
                    // Same reason as above: the technician or bay may have been taken by a duplicate that committed after the
                    // vehicle check. A duplicate must get its replay (or 422), not a 409 about resources it used itself.
                    if (key is not null && await RecheckAsync(session, command, key, requestHash!, outcome, ct) is { } duplicate)
                    {
                        return duplicate;
                    }

                    noResources = true;
                    break; // leaving the loop disposes the session: rolled back and its connection returned (see below)
                }

                var now = _clock.UtcNow;
                var appointment = new Appointment(
                    Guid.CreateVersion7(now),
                    dealership.Id,
                    command.CustomerId,
                    vehicle.Id,
                    serviceType.Id,
                    _strategy.Choose(technicians),
                    bayIds[0],
                    slot,
                    AppointmentStatus.Confirmed,
                    now);

                session.Add(appointment);
                var dto = AppointmentDto.From(appointment);
                if (key is not null)
                {
                    await session.SaveIdempotentResponseAsync(command.CustomerId, key, JsonSerializer.Serialize(dto), ct);
                }

                await session.CommitAsync(ct);
                return Result.Success(dto);
            }
            catch (BookingConflictException ex)
            {
                // Thrown by the claim (another request committed the key first) or by the commit (another request took
                // the technician or bay, or we were a deadlock victim or waited too long for a lock). All are handled the same way.
                var label = ex.Label;
                _telemetry.RecordConflict(label);
                span?.SetTag("constraint", label);

                if (ex.Constraint == BookingConstraints.Vehicle)
                {
                    return Result.Failure<AppointmentDto>(BookingErrors.VehicleAlreadyBooked);
                }

                // Retry with fresh data.
                if (attempt < MaxAttempts)
                {
                    _telemetry.RecordRetry();
                    span?.AddEvent(new ActivityEvent("BookingRetried"));
                }
            }
        }

        // No session is open here, and that matters: looking for alternatives needs a store connection of its own. Doing it
        // inside an attempt would hold one connection while waiting for another, so a full pool could never drain (P-1).
        var alternatives = await SuggestAsync(dealership, serviceType, localDate, start, vehicle.Id, ct);
        return Result.Failure<AppointmentDto>(noResources
            ? BookingErrors.NoResourcesAvailable(alternatives)
            : BookingErrors.Contention(alternatives));
    }

    /// <summary>Asks the store again whether this key was committed meanwhile. Null = nobody used it: carry on as before.</summary>
    private async Task<Result<AppointmentDto>?> RecheckAsync(
        IBookingSession session,
        BookAppointmentCommand command,
        string key,
        string requestHash,
        Outcome outcome,
        CancellationToken ct)
    {
        var again = await session.RecheckIdempotencyKeyAsync(command.CustomerId, key, requestHash, _clock.UtcNow, ct);

        return again.Outcome switch
        {
            IdempotencyOutcome.PayloadMismatch => Result.Failure<AppointmentDto>(BookingErrors.IdempotencyKeyReused),
            IdempotencyOutcome.Replay => Replay(again, outcome),
            _ => null,
        };
    }

    private static Result<AppointmentDto> Replay(IdempotencyClaim claim, Outcome outcome)
    {
        outcome.Replayed = true;
        return Result.Success(JsonSerializer.Deserialize<AppointmentDto>(claim.StoredResponse!)! with { Replayed = true });
    }

    private async Task<IReadOnlyList<SlotDto>> SuggestAsync(
        Dealership dealership,
        ServiceType serviceType,
        DateOnly localDate,
        DateTimeOffset requested,
        Guid vehicleId,
        CancellationToken ct)
    {
        var free = await _searcher.FindFreeSlotsForVehicleAsync(dealership, serviceType, localDate, vehicleId, ct);

        return free
            .OrderBy(s => (s.Start - requested).Duration())
            .ThenBy(s => s.Start)
            .Take(MaxSuggestions)
            .Select(s => new SlotDto(s.Start, s.End))
            .ToList();
    }
}
