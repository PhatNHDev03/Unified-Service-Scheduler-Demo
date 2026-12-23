using Microsoft.AspNetCore.Mvc;

namespace Keyloop.Scheduler.Api.Contracts;

// Documentation types for OpenAPI (spec 010): they describe the error bodies the API really writes. The server never builds
// these classes; ProblemResults / UnhandledExceptionHandler write the same JSON through ProblemDetails extensions.

/// <summary>An RFC 7807 error with the API's stable machine-readable <c>code</c> and the request's <c>traceId</c>.</summary>
public class ProblemResponse : ProblemDetails
{
    /// <summary>Stable snake_case code, for example <c>not_found</c>, <c>vehicle_already_booked</c>, <c>internal_error</c>.</summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>Quote this when reporting a problem; it ties the response to the server log.</summary>
    public string TraceId { get; set; } = string.Empty;
}

/// <summary>A <c>400</c>. Request-shape problems carry <c>errors</c> (camelCase field name to one message); business 400s do not.</summary>
public class ValidationProblemResponse : ProblemResponse
{
    /// <summary>Only for <c>code = validation_failed</c>. The key <c>body</c> means the body as a whole.</summary>
    public IDictionary<string, string[]>? Errors { get; set; }
}

/// <summary>A <c>409</c> for a slot that is taken: up to 3 free alternatives for the same service.</summary>
public sealed class SlotConflictProblemResponse : ProblemResponse
{
    /// <summary>Present for <c>no_resources_available</c> and <c>booking_contention</c>.</summary>
    public IReadOnlyList<SlotResponse>? SuggestedSlots { get; set; }
}
