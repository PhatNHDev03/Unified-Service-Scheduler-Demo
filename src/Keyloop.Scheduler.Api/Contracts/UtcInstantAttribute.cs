using System.ComponentModel.DataAnnotations;

namespace Keyloop.Scheduler.Api.Contracts;

/// <summary>
/// Validation attribute for a UTC instant sent as text (spec 010): the value must satisfy <see cref="UtcInstantParser"/>.
/// Being a property-level attribute, it runs together with <c>[Required]</c> and the other properties' checks, so one 400
/// lists <c>startUtc</c> even when other fields are missing too. A null or blank value is left to <c>[Required]</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter)]
public sealed class UtcInstantAttribute : ValidationAttribute
{
    public const string Message =
        "startUtc must be an ISO 8601 instant ending in Z or an offset such as +07:00, for example 2027-01-12T02:00:00Z.";

    public UtcInstantAttribute()
        : base(Message)
    {
    }

    public override bool IsValid(object? value) =>
        value is null || (value is string text && (string.IsNullOrWhiteSpace(text) || UtcInstantParser.TryParse(text, out _)));
}
