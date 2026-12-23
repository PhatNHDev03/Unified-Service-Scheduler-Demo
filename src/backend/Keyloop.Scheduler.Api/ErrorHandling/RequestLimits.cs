namespace Keyloop.Scheduler.Api.ErrorHandling;

/// <summary>Application-level request limits (spec 010). Kestrel enforces them; a breach surfaces as <c>413</c> ProblemDetails.</summary>
public static class RequestLimits
{
    /// <summary>
    /// The largest request body the API reads. A booking request is about 200 bytes; 64 KB leaves room for proxies and
    /// future fields while a 5 MB body of junk is refused instead of being buffered and parsed. Kestrel's own default is 30 MB.
    /// </summary>
    public const int MaxBodyBytes = 64 * 1024;
}
