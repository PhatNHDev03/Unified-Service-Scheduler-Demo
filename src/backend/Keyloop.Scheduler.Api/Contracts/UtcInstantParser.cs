using System.Globalization;

namespace Keyloop.Scheduler.Api.Contracts;

/// <summary>
/// Strict parser for the <c>startUtc</c> request field (spec 010): ISO 8601 date-time with seconds and an explicit
/// <c>Z</c> or <c>±hh:mm</c> designator, at most 7 fraction digits. Everything else is rejected.
/// </summary>
/// <remarks>
/// Why <see cref="DateTimeOffset.TryParseExact(string, string[], IFormatProvider, DateTimeStyles, out DateTimeOffset)"/>
/// and not <c>DateTime.TryParse</c>: the exact formats leave no room for a lenient reading, <c>AssumeUniversal</c> means the
/// server's local time zone is never consulted, and an instant outside year 1..9999 makes the call return false instead of
/// overflowing in a later <c>ToUniversalTime()</c>.
/// </remarks>
public static class UtcInstantParser
{
    private static readonly string[] Formats =
    [
        "yyyy-MM-dd'T'HH:mm:ss'Z'",
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'",
        "yyyy-MM-dd'T'HH:mm:sszzz",
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz",
    ];

    public static bool TryParse(string? text, out DateTimeOffset instant)
    {
        instant = default;

        // The 'zzz' specifier also accepts "+0700" and "+07"; the contract is exactly "Z" or "+hh:mm".
        if (text is null || !HasStrictDesignator(text))
        {
            return false;
        }

        if (!DateTimeOffset.TryParseExact(text, Formats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
        {
            return false;
        }

        instant = parsed.ToUniversalTime();
        return true;
    }

    private static bool HasStrictDesignator(string text)
    {
        if (text.EndsWith('Z'))
        {
            return true;
        }

        // ...+hh:mm or ...-hh:mm: sign, two digits, colon, two digits at the very end.
        return text.Length >= 6
            && text[^6] is '+' or '-'
            && char.IsAsciiDigit(text[^5]) && char.IsAsciiDigit(text[^4])
            && text[^3] == ':'
            && char.IsAsciiDigit(text[^2]) && char.IsAsciiDigit(text[^1]);
    }
}
