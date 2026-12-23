using Keyloop.Scheduler.Api.Contracts;
using Keyloop.Scheduler.Api.ErrorHandling;
using Keyloop.Scheduler.Application.Abstractions.Messaging;
using Keyloop.Scheduler.Application.Common.Pagination;
using Keyloop.Scheduler.Application.Lookups;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Keyloop.Scheduler.Api.Controllers;

[ApiController]
[Route("v1")]
public sealed class LookupsController : ControllerBase
{
    private const string ProblemJson = "application/problem+json";

    private readonly IQueryHandler<ListDealershipsQuery, CursorPagedResult<DealershipDto>> _listDealershipsHandler;
    private readonly IQueryHandler<ListServiceTypesQuery, IReadOnlyList<ServiceTypeDto>> _listServiceTypesHandler;
    private readonly IQueryHandler<ListCustomerVehiclesQuery, IReadOnlyList<VehicleDto>> _listCustomerVehiclesHandler;

    public LookupsController(
        IQueryHandler<ListDealershipsQuery, CursorPagedResult<DealershipDto>> listDealershipsHandler,
        IQueryHandler<ListServiceTypesQuery, IReadOnlyList<ServiceTypeDto>> listServiceTypesHandler,
        IQueryHandler<ListCustomerVehiclesQuery, IReadOnlyList<VehicleDto>> listCustomerVehiclesHandler)
    {
        _listDealershipsHandler = listDealershipsHandler;
        _listServiceTypesHandler = listServiceTypesHandler;
        _listCustomerVehiclesHandler = listCustomerVehiclesHandler;
    }

    /// <param name="limit">Page size, 1 to 100 (default 20).</param>
    /// <param name="cursor">The <c>nextCursor</c> of the previous page; omit for the first page.</param>
    /// <param name="isActive">Only dealerships with this flag.</param>
    [AllowAnonymous]
    [HttpGet("dealerships")]
    [ProducesResponseType(typeof(CursorPagedResponse<DealershipResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemResponse), StatusCodes.Status400BadRequest, ProblemJson)]
    [ProducesResponseType(typeof(ProblemResponse), StatusCodes.Status500InternalServerError, ProblemJson)]
    [ProducesResponseType(typeof(ProblemResponse), StatusCodes.Status503ServiceUnavailable, ProblemJson)]
    public async Task<ActionResult<CursorPagedResponse<DealershipResponse>>> GetDealerships(
        [FromQuery] int limit = ListDealershipsQuery.DefaultLimit,
        [FromQuery] string? cursor = null,
        [FromQuery] bool? isActive = null,
        CancellationToken ct = default)
    {
        // A malformed value is a client bug to report, not something to repair silently (a bad cursor used to restart at page 1,
        // which can loop a paging client forever). The handler still clamps as a second line of defence.
        ProblemResults.RejectRepeatedQueryParameters(this, "limit", "cursor", "isActive");

        if (limit is < 1 or > ListDealershipsQuery.MaxLimit)
        {
            ModelState.AddModelError("limit", $"limit must be between 1 and {ListDealershipsQuery.MaxLimit}.");
        }

        if (!string.IsNullOrWhiteSpace(cursor) && !DealershipCursor.TryDecode(cursor, out _))
        {
            ModelState.AddModelError("cursor", "cursor is not valid; send the nextCursor of a previous page.");
        }

        if (!ModelState.IsValid)
        {
            return ProblemResults.ValidationFailed(ControllerContext);
        }

        var result = await _listDealershipsHandler.HandleAsync(new ListDealershipsQuery(limit, cursor, isActive), ct);

        var response = new CursorPagedResponse<DealershipResponse>(
            result.Value.Items.Select(DealershipResponse.FromDto).ToList(),
            result.Value.NextCursor,
            result.Value.HasMore);

        return Ok(response);
    }

    [AllowAnonymous]
    [HttpGet("service-types")]
    [ProducesResponseType(typeof(ItemsResponse<ServiceTypeResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemResponse), StatusCodes.Status500InternalServerError, ProblemJson)]
    [ProducesResponseType(typeof(ProblemResponse), StatusCodes.Status503ServiceUnavailable, ProblemJson)]
    public async Task<ActionResult<ItemsResponse<ServiceTypeResponse>>> GetServiceTypes(CancellationToken ct = default)
    {
        var result = await _listServiceTypesHandler.HandleAsync(new ListServiceTypesQuery(), ct);

        return Ok(new ItemsResponse<ServiceTypeResponse>(result.Value.Select(ServiceTypeResponse.FromDto).ToList()));
    }

    [AllowAnonymous]
    [HttpGet("customers/{customerId:guid}/vehicles")]
    [ProducesResponseType(typeof(ItemsResponse<VehicleResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemResponse), StatusCodes.Status404NotFound, ProblemJson)]
    [ProducesResponseType(typeof(ProblemResponse), StatusCodes.Status500InternalServerError, ProblemJson)]
    [ProducesResponseType(typeof(ProblemResponse), StatusCodes.Status503ServiceUnavailable, ProblemJson)]
    public async Task<ActionResult<ItemsResponse<VehicleResponse>>> GetCustomerVehicles(
        Guid customerId,
        CancellationToken ct = default)
    {
        var result = await _listCustomerVehiclesHandler.HandleAsync(new ListCustomerVehiclesQuery(customerId), ct);

        if (!result.IsSuccess)
        {
            return ProblemResults.From(this, result.Error!);
        }

        return Ok(new ItemsResponse<VehicleResponse>(result.Value.Select(VehicleResponse.FromDto).ToList()));
    }
}
