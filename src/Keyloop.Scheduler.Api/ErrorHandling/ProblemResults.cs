using System.Text.RegularExpressions;
using Keyloop.Scheduler.Api.Contracts;
using Keyloop.Scheduler.Application.Appointments;
using Keyloop.Scheduler.Domain.Errors;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Keyloop.Scheduler.Api.ErrorHandling;

/// <summary>The one place where a <see cref="DomainError"/> or a binding failure becomes an HTTP status and an RFC 7807 body.</summary>
public static partial class ProblemResults
{
    public const string ValidationFailedCode = "validation_failed";

    /// <summary>Key used in <c>errors</c> for a problem with the request body as a whole (not one property).</summary>
    public const string BodyKey = "body";

    public static ObjectResult From(ControllerBase controller, DomainError error)
    {
        var (status, title) = error.Kind switch
        {
            ErrorKind.NotFound => (StatusCodes.Status404NotFound, "Not Found"),
            ErrorKind.Conflict => (StatusCodes.Status409Conflict, "Conflict"),
            ErrorKind.Unprocessable => (StatusCodes.Status422UnprocessableEntity, "Unprocessable Entity"),
            _ => (StatusCodes.Status400BadRequest, "Bad Request"),
        };

        var problem = controller.ProblemDetailsFactory.CreateProblemDetails(
            controller.HttpContext,
            statusCode: status,
            title: title,
            detail: error.Message);
        problem.Extensions["code"] = error.Code;

        if (error is SlotConflictError conflict)
        {
            problem.Extensions["suggestedSlots"] = conflict.SuggestedSlots.Select(SlotResponse.FromDto).ToList();
        }

        return AsProblemJson(problem, status);
    }

    /// <summary>
    /// A <c>400</c> with <c>code = validation_failed</c> and an <c>errors</c> object. Keys are the camelCase names of the
    /// request's own properties or parameters (or <c>body</c>), each value is one short sentence, and nothing the client sent
    /// is echoed back: the keys come from the action's signature, never from the client's text.
    /// </summary>
    public static ObjectResult ValidationFailed(ActionContext context)
    {
        // The request body is bound to a parameter (e.g. "request"); a problem with the body itself is reported as "body".
        var bodyParameter = context.ActionDescriptor.Parameters
            .FirstOrDefault(p => p.BindingInfo?.BindingSource == BindingSource.Body)?.Name;
        var knownKeys = KnownKeys(context);

        var clean = new ModelStateDictionary();
        var bodyRequiredNoise = false;
        foreach (var (rawKey, entry) in context.ModelState)
        {
            if (entry.Errors.Count == 0)
            {
                continue;
            }

            // "The request field is required" / "A non-empty request body is required" accompany every property-level body error;
            // they only matter when nothing more specific was reported.
            if (rawKey.Length == 0 || rawKey == bodyParameter)
            {
                bodyRequiredNoise = true;
                continue;
            }

            var (key, message) = Describe(rawKey, entry, bodyParameter, knownKeys);

            // One message per key: the framework often reports the same field twice (a parse error and "is required").
            if (!clean.ContainsKey(key))
            {
                clean.AddModelError(key, message);
            }
        }

        if (clean.ErrorCount == 0 && bodyRequiredNoise)
        {
            clean.AddModelError(BodyKey, BodyMustBeJsonMessage);
        }

        var factory = context.HttpContext.RequestServices.GetRequiredService<ProblemDetailsFactory>();
        var problem = factory.CreateValidationProblemDetails(
            context.HttpContext,
            clean,
            statusCode: StatusCodes.Status400BadRequest,
            title: "Validation failed",
            detail: ValidationDetail);
        problem.Extensions["code"] = ValidationFailedCode;

        return AsProblemJson(problem, StatusCodes.Status400BadRequest);
    }

    /// <summary>The <c>400 validation_failed</c> for a body that cannot even be decoded (wrong charset). Written by the exception handler.</summary>
    internal static ValidationProblemDetails UnreadableBody()
    {
        var problem = new ValidationProblemDetails(new Dictionary<string, string[]> { [BodyKey] = [BodyMustBeJsonMessage] })
        {
            Status = StatusCodes.Status400BadRequest,
            Title = "Validation failed",
            Detail = ValidationDetail,
            Type = "https://tools.ietf.org/html/rfc9110#section-15.5.1",
        };
        problem.Extensions["code"] = ValidationFailedCode;
        return problem;
    }

    /// <summary>
    /// Adds a <c>400</c> error for every listed query parameter that was sent more than once: the binder would silently use
    /// one of the values, which hides a client bug (spec 010).
    /// </summary>
    public static void RejectRepeatedQueryParameters(ControllerBase controller, params string[] names)
    {
        foreach (var name in names)
        {
            if (controller.Request.Query.TryGetValue(name, out var values) && values.Count > 1)
            {
                controller.ModelState.AddModelError(name, $"{name} must be given only once.");
            }
        }
    }

    private const string ValidationDetail = "One or more fields are missing or invalid. See 'errors'.";
    private const string BodyMustBeJsonMessage = "The request body must be a valid JSON object.";

    // System.Text.Json says this when the JSON is well formed but a value has the wrong type or format; every other JSON error
    // (syntax, truncation, depth) is about the body as a whole, even though the framework reports the path where the reader stopped.
    private const string JsonConversionFailure = "The JSON value could not be converted";

    private static ObjectResult AsProblemJson(ProblemDetails problem, int status)
    {
        var result = new ObjectResult(problem) { StatusCode = status };
        result.ContentTypes.Add("application/problem+json");
        return result;
    }

    // The only keys an answer may contain: the action's own parameters and the properties of its body type, camelCased.
    private static HashSet<string> KnownKeys(ActionContext context)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parameter in context.ActionDescriptor.Parameters)
        {
            if (parameter.BindingInfo?.BindingSource == BindingSource.Body)
            {
                foreach (var property in parameter.ParameterType.GetProperties())
                {
                    keys.Add(LowerFirst(property.Name));
                }
            }
            else
            {
                keys.Add(parameter.Name);
            }
        }

        return keys;
    }

    // Binding keys come in several spellings: "$.dealershipId" (JSON), "DealershipId" (DataAnnotations on a record), "$" (whole
    // body), "request" (body parameter) and "dealershipId" (query). One spelling out: the camelCase name of a known property,
    // or "body" when the key is not one (client-chosen text such as an unknown JSON property, or a JSON syntax error).
    private static (string Key, string Message) Describe(string rawKey, ModelStateEntry entry, string? bodyParameter, HashSet<string> knownKeys)
    {
        var isJsonPath = rawKey.StartsWith('$');
        var path = isJsonPath ? rawKey[1..].TrimStart('.') : rawKey;
        if (bodyParameter is not null && path.StartsWith(bodyParameter + ".", StringComparison.Ordinal))
        {
            path = path[(bodyParameter.Length + 1)..];
        }

        var key = LowerFirst(path);
        var jsonSyntaxError = isJsonPath && !entry.Errors.Any(e => e.ErrorMessage.StartsWith(JsonConversionFailure, StringComparison.Ordinal));

        if (jsonSyntaxError || !knownKeys.Contains(key) || !KeyShape().IsMatch(key))
        {
            return (BodyKey, BodyMustBeJsonMessage);
        }

        return (key, DescribeFirstError(isJsonPath, key, entry));
    }

    private static string LowerFirst(string segment) =>
        segment.Length == 0 || char.IsLower(segment[0]) ? segment : char.ToLowerInvariant(segment[0]) + segment[1..];

    // A conversion failure ("The value 'abc' is not valid", "The JSON value could not be converted to System.Guid. Path: ...")
    // carries the client's input or an internal type name, so it is replaced. Our own messages (Required, controller checks,
    // BindRequired) are already one clean sentence and are kept. One message per key keeps the answer to one sentence.
    private static string DescribeFirstError(bool isJsonPath, string key, ModelStateEntry entry)
    {
        // The binder echoes the attempted value between quotes ("The value 'a' is not valid for date."). Our own hints never
        // quote a value, so a bare substring test would wrongly flag "date must be ... YYYY-MM-DD" when the client sent "a" or "MM".
        var conversionFailed = isJsonPath
            || (entry.AttemptedValue is { } attempted && entry.Errors.Any(e => e.ErrorMessage.Contains($"'{attempted}'", StringComparison.Ordinal)))
            || entry.Errors.Any(e => e.Exception is not null);
        if (conversionFailed)
        {
            return $"{key} has an invalid value or type.";
        }

        var message = entry.Errors.Select(e => e.ErrorMessage).FirstOrDefault(m => !string.IsNullOrWhiteSpace(m));
        return message is null || InternalText().IsMatch(message) ? $"{key} is invalid." : message;
    }

    [GeneratedRegex(@"System\.|Nullable|Path:|LineNumber|Exception|\$")]
    private static partial Regex InternalText();

    [GeneratedRegex(@"^[a-z][A-Za-z0-9]{0,39}$")]
    private static partial Regex KeyShape();
}
