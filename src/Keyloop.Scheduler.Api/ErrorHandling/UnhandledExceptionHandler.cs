using System.Diagnostics;
using System.Globalization;
using System.Text;
using Keyloop.Scheduler.Application.Abstractions;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Keyloop.Scheduler.Api.ErrorHandling;

/// <summary>
/// Last stop for exceptions that leave the pipeline (spec 010). Four kinds:
/// <list type="bullet">
/// <item>The client's own fault inside the pipeline (<see cref="BadHttpRequestException"/>: body too large, body timed out,
/// body shorter than its Content-Length): its own status (413, 408, 400), logged at Information.</item>
/// <item>A body that cannot be decoded in its declared charset (<see cref="DecoderFallbackException"/>): the same
/// <c>400 validation_failed</c> as any other unreadable body.</item>
/// <item>The database cannot be used right now (the store's <see cref="IStoreOutageDetector"/> says so): <c>503
/// service_unavailable</c> with <c>Retry-After</c>, logged at Error with the cause.</item>
/// <item>Anything else: a generic <c>500</c> ProblemDetails (<c>code = internal_error</c> + <c>traceId</c>), logged at Error with
/// the same trace id. Nothing from the exception is returned to the client.</item>
/// </list>
/// A client that aborts the request never reaches this class: the framework's exception middleware recognises an
/// <see cref="OperationCanceledException"/> with <c>RequestAborted</c> set and logs nothing (characterised by a test).
/// </summary>
/// <remarks>
/// Written explicitly instead of relying on the built-in ProblemDetails writer: for MVC endpoints that writer can silently
/// write nothing, which left an empty 500 body. When an <see cref="IExceptionHandler"/> reports "handled", the framework does
/// not log the exception itself, so this class does. If writing the answer fails too, that is logged and the handler still
/// reports "handled": a rethrow would reach the developer exception page, which shows stack traces in Development.
/// </remarks>
public sealed partial class UnhandledExceptionHandler : IExceptionHandler
{
    /// <summary>Seconds a client is asked to wait after a <c>503</c>.</summary>
    private const int RetryAfterSeconds = 5;

    private readonly ILogger<UnhandledExceptionHandler> _logger;
    private readonly IEnumerable<IStoreOutageDetector> _outageDetectors; // none with the in-memory store

    public UnhandledExceptionHandler(ILogger<UnhandledExceptionHandler> logger, IEnumerable<IStoreOutageDetector> outageDetectors)
    {
        _logger = logger;
        _outageDetectors = outageDetectors;
    }

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var traceId = Activity.Current?.Id ?? httpContext.TraceIdentifier;
        var method = httpContext.Request.Method;
        var path = httpContext.Request.Path.Value ?? string.Empty;

        if (exception is BadHttpRequestException clientFault)
        {
            LogClientRequestRejected(_logger, method, path, clientFault.StatusCode, traceId);
            await TryWriteAsync(httpContext, ClientFault(clientFault.StatusCode), clientFault.StatusCode, cancellationToken, logFailure: false, traceId);
            return true;
        }

        if (IsUndecodableBody(exception))
        {
            LogClientRequestRejected(_logger, method, path, StatusCodes.Status400BadRequest, traceId);
            await TryWriteAsync(httpContext, ProblemResults.UnreadableBody(), StatusCodes.Status400BadRequest, cancellationToken, logFailure: false, traceId);
            return true;
        }

        if (_outageDetectors.Any(detector => detector.IsStoreUnavailable(exception)))
        {
            LogStoreUnavailable(_logger, exception, traceId, method, path);
            httpContext.Response.Headers.RetryAfter = RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            await TryWriteAsync(httpContext, Unavailable(), StatusCodes.Status503ServiceUnavailable, cancellationToken, logFailure: true, traceId);
            return true;
        }

        LogUnhandled(_logger, exception, traceId, method, path);

        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status500InternalServerError,
            Type = "https://tools.ietf.org/html/rfc9110#section-15.6.1",
        };
        await TryWriteAsync(httpContext, problem, StatusCodes.Status500InternalServerError, cancellationToken, logFailure: true, traceId);
        return true;
    }

    private static bool IsUndecodableBody(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is DecoderFallbackException)
            {
                return true;
            }
        }

        return false;
    }

    private static ProblemDetails Unavailable() => new()
    {
        Status = StatusCodes.Status503ServiceUnavailable,
        Title = "Service Unavailable",
        Detail = "The database cannot take this request right now. Try again shortly. When retrying a booking, send the " +
            "same Idempotency-Key: the first attempt may have been saved.",
        Type = "https://tools.ietf.org/html/rfc9110#section-15.6.4",
    };

    private static ProblemDetails ClientFault(int status) => new()
    {
        Status = status,
        Title = status switch
        {
            StatusCodes.Status408RequestTimeout => "Request Timeout",
            StatusCodes.Status413PayloadTooLarge => "Payload Too Large",
            _ => "Bad Request",
        },
        Detail = status switch
        {
            StatusCodes.Status408RequestTimeout => "The request body was not received in time.",
            StatusCodes.Status413PayloadTooLarge => $"The request body is larger than the {RequestLimits.MaxBodyBytes} bytes this API accepts.",
            _ => "The request could not be read.",
        },
        Type = status switch
        {
            StatusCodes.Status408RequestTimeout => "https://tools.ietf.org/html/rfc9110#section-15.5.9",
            StatusCodes.Status413PayloadTooLarge => "https://tools.ietf.org/html/rfc9110#section-15.5.14",
            _ => "https://tools.ietf.org/html/rfc9110#section-15.5.1",
        },
    };

    private async Task TryWriteAsync(
        HttpContext httpContext, ProblemDetails problem, int status, CancellationToken cancellationToken, bool logFailure, string traceId)
    {
        try
        {
            ErrorHandlingExtensions.Normalize(problem, httpContext);
            httpContext.Response.StatusCode = status;
            await httpContext.Response.WriteAsJsonAsync(problem, problem.GetType(), options: null, contentType: "application/problem+json", cancellationToken);
        }
        catch (Exception writeFailure)
        {
            if (logFailure)
            {
                LogResponseNotWritten(_logger, writeFailure, traceId);
            }
        }
    }

    [LoggerMessage(
        EventId = 1900,
        EventName = "UnhandledException",
        Level = LogLevel.Error,
        Message = "UnhandledException: {Method} {Path} failed, traceId {TraceId}")]
    private static partial void LogUnhandled(ILogger logger, Exception exception, string traceId, string method, string path);

    [LoggerMessage(
        EventId = 1901,
        EventName = "ClientRequestRejected",
        Level = LogLevel.Information,
        Message = "ClientRequestRejected: {Method} {Path} answered {Status}, traceId {TraceId}")]
    private static partial void LogClientRequestRejected(ILogger logger, string method, string path, int status, string traceId);

    [LoggerMessage(
        EventId = 1902,
        EventName = "ErrorResponseNotWritten",
        Level = LogLevel.Error,
        Message = "ErrorResponseNotWritten: the error answer could not be written, traceId {TraceId}")]
    private static partial void LogResponseNotWritten(ILogger logger, Exception exception, string traceId);

    [LoggerMessage(
        EventId = 1903,
        EventName = "StoreUnavailable",
        Level = LogLevel.Error,
        Message = "StoreUnavailable: {Method} {Path} answered 503, traceId {TraceId}")]
    private static partial void LogStoreUnavailable(ILogger logger, Exception exception, string traceId, string method, string path);
}
