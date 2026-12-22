using System.Globalization;
using Keyloop.Scheduler.Api.Contracts;
using Keyloop.Scheduler.Api.ErrorHandling;
using Keyloop.Scheduler.Application.Abstractions.Messaging;
using Keyloop.Scheduler.Application.Availability;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Keyloop.Scheduler.Api.Controllers;

[ApiController]
[Route("v1")]
public sealed class AvailabilityController : ControllerBase
{
    private const string DateFormat = "yyyy-MM-dd";
    private const string ProblemJson = "application/problem+json";

    private readonly IQueryHandler<GetAvailabilityQuery, AvailabilityDto> _handler;

    public AvailabilityController(IQueryHandler<GetAvailabilityQuery, AvailabilityDto> handler)
    {
        _handler = handler;
    }

    /// <param name="date">Dealership-local calendar date, strictly <c>YYYY-MM-DD</c>.</param>
    [AllowAnonymous]
    [HttpGet("availability")]
    [ProducesResponseType(typeof(AvailabilityResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemResponse), StatusCodes.Status400BadRequest, ProblemJson)]
    [ProducesResponseType(typeof(ProblemResponse), StatusCodes.Status404NotFound, ProblemJson)]
    [ProducesResponseType(typeof(ProblemResponse), StatusCodes.Status500InternalServerError, ProblemJson)]
    [ProducesResponseType(typeof(ProblemResponse), StatusCodes.Status503ServiceUnavailable, ProblemJson)]
    public async Task<ActionResult<AvailabilityResponse>> GetAvailability(
        [BindRequired, FromQuery] Guid dealershipId,
        [BindRequired, FromQuery] Guid serviceTypeId,
        [BindRequired, FromQuery] string? date = null,
        CancellationToken ct = default)
    {
        ProblemResults.RejectRepeatedQueryParameters(this, "dealershipId", "serviceTypeId", "date");

        // [BindRequired] reports a missing date; an empty one (date=) binds as null and gets the same format hint as a malformed one.
        // DateOnly's own binder is lenient ("12-01-2027" parses as MM-dd-yyyy), so the format is checked explicitly.
        var day = default(DateOnly);
        if (string.IsNullOrEmpty(date))
        {
            ModelState.AddModelError("date", "date is required, as a calendar date in the form YYYY-MM-DD.");
        }
        else if (!DateOnly.TryParseExact(date, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out day)
            && ModelState.GetValidationState("date") != ModelValidationState.Invalid)
        {
            ModelState.AddModelError("date", "date must be a calendar date in the form YYYY-MM-DD.");
        }

        if (!ModelState.IsValid)
        {
            return ProblemResults.ValidationFailed(ControllerContext);
        }

        var result = await _handler.HandleAsync(new GetAvailabilityQuery(dealershipId, serviceTypeId, day), ct);

        if (!result.IsSuccess)
        {
            return ProblemResults.From(this, result.Error!);
        }

        return Ok(AvailabilityResponse.FromDto(result.Value));
    }
}
