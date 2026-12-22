namespace Keyloop.Scheduler.Domain.Common;

/// <summary>Constructor argument checks shared by the entities (one place for the message wording).</summary>
internal static class Guard
{
    public static Guid NotEmpty(Guid value, string paramName) =>
        value == Guid.Empty
            ? throw new ArgumentException("Id must not be empty.", paramName)
            : value;

    /// <summary>Returns the trimmed value; throws for null, empty or whitespace.</summary>
    public static string NotBlank(string? value, string paramName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, paramName);
        return value.Trim();
    }

    public static TEnum Defined<TEnum>(TEnum value, string paramName) where TEnum : struct, Enum =>
        Enum.IsDefined(value)
            ? value
            : throw new ArgumentException($"{typeof(TEnum).Name} value is not defined.", paramName);
}
