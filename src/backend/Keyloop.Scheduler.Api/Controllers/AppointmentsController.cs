using System.Globalization;
using Keyloop.Scheduler.Api.Contracts;
using Keyloop.Scheduler.Api.ErrorHandling;
using Keyloop.Scheduler.Application.Abstractions.Messaging;
using Keyloop.Scheduler.Application.Appointments;
using Keyloop.Scheduler.Domain.Errors;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Keyloop.Scheduler.Api.Controllers;

[ApiController]
[Route("v1/appointments")]
public sealed class AppointmentsController : ControllerBase
{
    private const string IdempotencyKeyHeader = "Idempotency-Key";
    private const string ProblemJson = "application/problem+json";

    // Named events (spec 006): log lines carry ids only, never names, emails or VINs.
    private static readonly EventId BookingConfirmedEvent = new(1001, "BookingConfirmed");
    private static readonly EventId BookingRejectedEvent = new(1002, "BookingRejected");
    private static readonly EventId AppointmentCancelledEvent = new(1003, "AppointmentCancelled");
    private static readonly EventId CancelRejectedEvent = new(1004, "CancelRejected");
    private static readonly EventId BookingReplayedEvent = new(1005, "BookingReplayed");

    private readonly ICommandHandler<BookAppointmentCommand, AppointmentDto> _bookHandler;
    private readonly IQueryHandler<GetAppointmentQuery, AppointmentDto> _getHandler;
    private readonly ICommandHandler<CancelAppointmentCommand, AppointmentDto> _cancelHandler;
    private readonly ILogger<AppointmentsController> _logger;

    public AppointmentsController(
        ICommandHandler<BookAppointmentCommand, AppointmentDto> bookHandler,
        IQueryHandler<GetAppointmentQuery, AppointmentDto> getHandler,
        ICommandHandler<CancelAppointmentCommand, AppointmentDto> cancelHandler,
        ILogger<AppointmentsController> logger)
    {
        _bookHandler = bookHandler;
        _getHandler = getHandler;
        _cancelHandler = cancelHandler;
        _logger = logger;
    }

    /// <summary>
    /// Books an appointment; the server chooses the technician and the bay. Send <c>Idempotency-Key</c> to make a retry safe:
    /// the same key with the same body returns the first response, with a different body it is a 422.
    /// </summary>
    [AllowAnonymous]
    [HttpPost]
    [ProducesResponseType(typeof(AppointmentResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemResponse), StatusCodes.Status400BadRequest, ProblemJson)]
    [ProducesResponseType(typeof(ProblemResponse), StatusCodes.Status404NotFound, ProblemJson)]
    [ProducesResponseType(typeof(SlotConflictProblemResponse), StatusCodes.Status409Conflict, ProblemJson)]
    [ProducesResponseType(typeof(ProblemResponse), StatusCodes.Status413PayloadTooLarge, ProblemJson)]
    [ProducesResponseType(typeof(ProblemResponse), StatusCodes.Status415UnsupportedMediaType, ProblemJson)]
    [ProducesResponseType(typeof(ProblemResponse), StatusCodes.Status422UnprocessableEntity, ProblemJson)]
    [ProducesResponseType(typeof(ProblemResponse), StatusCodes.Status500InternalServerError, ProblemJson)]
    [ProducesResponseType(typeof(ProblemResponse), StatusCodes.Status503ServiceUnavailable, ProblemJson)]
    public async Task<IActionResult> Book(
        [FromBody] BookAppointmentRequest request,
        [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        // [Required] and [UtcInstant] on the request already turn a missing or unparsable startUtc into a 400 that lists every
        // bad field at once, before this line: so a bad startUtc is also reported ahead of a bad Idempotency-Key below.
        // This check is the safety net for the parse itself.
        if (!UtcInstantParser.TryParse(request.StartUtc, out var startUtc))
        {
            ModelState.AddModelError("startUtc", UtcInstantAttribute.Message);
            return ProblemResults.ValidationFailed(ControllerContext);
        }

        // Read the raw header: model binding turns a blank value into null, which would hide an invalid key.
        if (Request.Headers.TryGetValue(IdempotencyKeyHeader, out var headerValues))
        {
            // Sent twice: no single value is the key. An empty one gets the same refusal from the handler, so it is logged
            // and counted like any other invalid key (review finding 006-L4).
            idempotencyKey = headerValues.Count == 1 ? headerValues[0] : string.Empty;
        }

        var command = new BookAppointmentCommand(
            request.DealershipId!.Value,
            request.CustomerId!.Value,
            request.VehicleId!.Value,
            request.ServiceTypeId!.Value,
            startUtc,
            idempotencyKey);

        var result = await _bookHandler.HandleAsync(command, ct);

        if (!result.IsSuccess)
        {
            // Conflicts are normal business outcomes, not faults: Information, not Error.
            _logger.LogInformation(
                BookingRejectedEvent,
                "BookingRejected: {Code} (dealership {DealershipId}, start {StartUtc})",
                result.Error!.Code,
                command.DealershipId,
                // A string, not the DateTimeOffset: a structured sink would format the object with its own culture.
                command.StartUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
            return ProblemResults.From(this, result.Error);
        }

        var response = AppointmentResponse.FromDto(result.Value);
        if (result.Value.Replayed)
        {
            // Same 201 and body as the first time, but nothing new was booked: not a BookingConfirmed (spec 005, 006).
            _logger.LogInformation(
                BookingReplayedEvent,
                "BookingReplayed: appointment {AppointmentId} at dealership {DealershipId}",
                response.Id,
                response.DealershipId);
            return Created($"/v1/appointments/{response.Id}", response);
        }

        _logger.LogInformation(
            BookingConfirmedEvent,
            "BookingConfirmed: appointment {AppointmentId} at dealership {DealershipId} with technician {TechnicianId} in bay {ServiceBayId}",
            response.Id,
            response.DealershipId,
            response.TechnicianId,
            response.ServiceBayId);
        return Created($"/v1/appointments/{response.Id}", response);
    }

    [AllowAnonymous]
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(AppointmentResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemResponse), StatusCodes.Status404NotFound, ProblemJson)]
    [ProducesResponseType(typeof(ProblemResponse), StatusCodes.Status500InternalServerError, ProblemJson)]
    [ProducesResponseType(typeof(ProblemResponse), StatusCodes.Status503ServiceUnavailable, ProblemJson)]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct = default)
    {
        var result = await _getHandler.HandleAsync(new GetAppointmentQuery(id), ct);

        return result.IsSuccess
            ? Ok(AppointmentResponse.FromDto(result.Value))
            : ProblemResults.From(this, result.Error!);
    }

    /// <summary>Cancels an upcoming appointment. Cancelling one that is already cancelled also returns 204.</summary>
    [AllowAnonymous]
    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemResponse), StatusCodes.Status404NotFound, ProblemJson)]
    [ProducesResponseType(typeof(ProblemResponse), StatusCodes.Status409Conflict, ProblemJson)]
    [ProducesResponseType(typeof(ProblemResponse), StatusCodes.Status500InternalServerError, ProblemJson)]
    [ProducesResponseType(typeof(ProblemResponse), StatusCodes.Status503ServiceUnavailable, ProblemJson)]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct = default)
    {
        var result = await _cancelHandler.HandleAsync(new CancelAppointmentCommand(id), ct);

        if (!result.IsSuccess)
        {
            _logger.LogInformation(CancelRejectedEvent, "CancelRejected: appointment {AppointmentId}, {Code}", id, result.Error!.Code);
            return ProblemResults.From(this, result.Error);
        }

        _logger.LogInformation(
            AppointmentCancelledEvent,
            "AppointmentCancelled: appointment {AppointmentId} at dealership {DealershipId}",
            id,
            result.Value.DealershipId);
        return NoContent();
    }
}
