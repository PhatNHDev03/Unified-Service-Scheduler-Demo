namespace Keyloop.Scheduler.Domain.Errors;

/// <summary>What kind of failure this is; the API turns it into an HTTP status in one place.</summary>
public enum ErrorKind
{
    /// <summary>The request breaks a rule (400).</summary>
    Validation,

    /// <summary>A referenced thing does not exist (404).</summary>
    NotFound,

    /// <summary>A valid request that cannot be satisfied right now, such as a taken slot (409).</summary>
    Conflict,

    /// <summary>Well-formed but contradicts something already stored, such as an idempotency key reused with another body (422).</summary>
    Unprocessable,
}

public record DomainError(string Code, string Message, ErrorKind Kind = ErrorKind.Validation);
