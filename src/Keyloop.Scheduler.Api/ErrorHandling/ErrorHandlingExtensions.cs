using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Keyloop.Scheduler.Api.ErrorHandling;

/// <summary>
/// Spec 010: every error the API returns is <c>application/problem+json</c> with a stable <c>code</c> and a <c>traceId</c>.
/// <list type="bullet">
/// <item>Controller-produced errors (business, validation) go through <see cref="ProblemResults"/>.</item>
/// <item>Everything else (unknown route, wrong method, wrong media type, unhandled exception) is written by the built-in
/// <c>UseStatusCodePages</c> / <c>UseExceptionHandler</c> through <c>IProblemDetailsService</c>, customised here.</item>
/// </list>
/// </summary>
public static class ErrorHandlingExtensions
{
    public const string InternalErrorCode = "internal_error";

    public const string ServiceUnavailableCode = "service_unavailable";

    public static IServiceCollection AddSchedulerErrorHandling(this IServiceCollection services)
    {
        services.AddExceptionHandler<UnhandledExceptionHandler>();
        services.AddProblemDetails(options => options.CustomizeProblemDetails =
            context => Normalize(context.ProblemDetails, context.HttpContext));

        // Our own factory returns the camelCase, code-carrying 400. MVC's client-error mapping stays on: it turns the bodiless
        // 415 of [FromBody] into a ProblemDetails, built by the same factory and therefore customised the same way.
        services.Configure<ApiBehaviorOptions>(options => options.InvalidModelStateResponseFactory = ProblemResults.ValidationFailed);

        return services;
    }

    /// <summary>
    /// Call first in the pipeline. <c>UseExceptionHandler</c> catches whatever the pipeline below throws; <c>UseStatusCodePages</c>
    /// gives a body to bodiless responses (unknown route, wrong method) after routing has run: routing failures are status codes,
    /// not exceptions.
    /// </summary>
    public static WebApplication UseSchedulerErrorHandling(this WebApplication app)
    {
        // In Development the developer exception page would sit in front; this handler is inside it and catches first,
        // so the same ProblemDetails is returned in every environment.
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        return app;
    }

    /// <summary>Adds the stable <c>code</c> and <c>traceId</c> (unless already set) and keeps 5xx bodies generic.</summary>
    internal static void Normalize(ProblemDetails problem, HttpContext httpContext)
    {
        var status = problem.Status ?? httpContext.Response.StatusCode;

        problem.Extensions.TryAdd("code", CodeFor(status));
        problem.Extensions.TryAdd("traceId", Activity.Current?.Id ?? httpContext.TraceIdentifier);

        // 503 is the one 5xx with something to say: what happened is "not now", and the handler words it (spec 010).
        if (status >= StatusCodes.Status500InternalServerError && status != StatusCodes.Status503ServiceUnavailable)
        {
            // Never forward exception text: some environments fill Detail.
            problem.Title = "An unexpected error occurred.";
            problem.Detail = "The server could not complete the request. Quote the traceId when reporting it.";
        }
    }

    // Generic code per status for responses that did not get one from a controller or from UnhandledExceptionHandler.
    // 406 and 429 are not listed: nothing here can produce them (no content-negotiation refusal, no rate limiting); they would
    // fall back to "client_error" if ever added without a code.
    internal static string CodeFor(int status) => status switch
    {
        StatusCodes.Status400BadRequest => "bad_request",
        StatusCodes.Status401Unauthorized => "unauthorized",
        StatusCodes.Status403Forbidden => "forbidden",
        StatusCodes.Status404NotFound => "not_found",
        StatusCodes.Status405MethodNotAllowed => "method_not_allowed",
        StatusCodes.Status408RequestTimeout => "request_timeout",
        StatusCodes.Status409Conflict => "conflict",
        StatusCodes.Status413PayloadTooLarge => "payload_too_large",
        StatusCodes.Status415UnsupportedMediaType => "unsupported_media_type",
        StatusCodes.Status422UnprocessableEntity => "unprocessable_entity",
        StatusCodes.Status503ServiceUnavailable => ServiceUnavailableCode,
        >= StatusCodes.Status500InternalServerError => InternalErrorCode,
        _ => "client_error",
    };
}
