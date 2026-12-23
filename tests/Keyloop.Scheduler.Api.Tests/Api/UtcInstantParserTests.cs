using Keyloop.Scheduler.Api.Contracts;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Api;

/// <summary>Spec 010: <c>startUtc</c> is ISO 8601 with <c>Z</c> or <c>±hh:mm</c>; nothing else, and never a server-time-zone guess.</summary>
public sealed class UtcInstantParserTests
{
    [Theory]
    [InlineData("2027-01-12T02:00:00Z", "2027-01-12T02:00:00.0000000Z")]
    [InlineData("2027-01-12T02:00:00.5Z", "2027-01-12T02:00:00.5000000Z")]
    [InlineData("2027-01-12T02:00:00.1234567Z", "2027-01-12T02:00:00.1234567Z")]
    [InlineData("2027-01-12T09:00:00+07:00", "2027-01-12T02:00:00.0000000Z")]
    [InlineData("2027-01-12T02:00:00.5+07:00", "2027-01-11T19:00:00.5000000Z")]
    [InlineData("2027-01-11T21:00:00-05:00", "2027-01-12T02:00:00.0000000Z")]
    [InlineData("2027-01-12T02:00:00+00:00", "2027-01-12T02:00:00.0000000Z")]
    [InlineData("0001-01-01T00:00:00Z", "0001-01-01T00:00:00.0000000Z")]
    [InlineData("2027-01-12T02:00:00-00:00", "2027-01-12T02:00:00.0000000Z")]   // negative zero offset is still UTC
    [InlineData("2027-01-12T16:00:00+14:00", "2027-01-12T02:00:00.0000000Z")]   // the largest positive offset
    [InlineData("2027-01-11T12:00:00-14:00", "2027-01-12T02:00:00.0000000Z")]   // the largest negative offset
    [InlineData("2027-01-12T02:00:00.1234560Z", "2027-01-12T02:00:00.1234560Z")] // 7 fraction digits, trailing zero kept as a value
    [InlineData("2027-01-12T23:59:59Z", "2027-01-12T23:59:59.0000000Z")]
    public void TryParse_IsoInstantWithDesignator_ReturnsTheSameInstantInUtc(string text, string expectedUtc)
    {
        UtcInstantParser.TryParse(text, out var instant).ShouldBeTrue();

        instant.Offset.ShouldBe(TimeSpan.Zero);
        instant.UtcDateTime.ToString("O").ShouldBe(expectedUtc);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("yesterday")]
    [InlineData("1735689600")]
    [InlineData("2027-01-12")]
    [InlineData("2027-01-12T02:00:00")]            // no designator: would be read in the server's time zone
    [InlineData("2027-01-12T02:00Z")]              // no seconds
    [InlineData("2027-01-12 02:00:00Z")]           // space instead of T
    [InlineData("2027-01-12T02:00:00+0700")]       // offset without colon
    [InlineData("2027-01-12T02:00:00+07")]         // offset without minutes
    [InlineData("2027-01-12T02:00:00+15:00")]      // offset beyond +14:00
    [InlineData("2027-01-12T02:00:00.12345678Z")]  // more than 7 fraction digits
    [InlineData("2027-01-12T02:00:00.12345670Z")]  // 8 digits even when the last is a zero
    [InlineData("2027-01-12T02:00:00+14:01")]      // offset one minute beyond +14:00
    [InlineData("2027-01-12T02:00:00-14:01")]
    [InlineData("2027-01-12T02:00:00z")]           // lowercase designator
    [InlineData("2027-01-12t02:00:00Z")]           // lowercase T
    [InlineData("2027-01-12T02:00:60Z")]           // leap second
    [InlineData("2027-01-12T02:00:00+07:60")]      // minutes of an offset out of range
    [InlineData("2027-01-12T02:00:00 +07:00")]     // space before the offset
    [InlineData("2027-01-12T02:00:00ZZ")]
    [InlineData("2027-01-12T02:00:00Z ")]
    [InlineData(" 2027-01-12T02:00:00Z")]
    [InlineData("12/01/2027 02:00:00Z")]
    [InlineData("2027-02-30T02:00:00Z")]
    [InlineData("2027-01-12T24:00:00Z")]
    [InlineData("0001-01-01T00:00:00+14:00")]      // would be before 0001-01-01 in UTC
    [InlineData("9999-12-31T23:59:59.9999999-14:00")] // would be after 9999-12-31 in UTC
    public void TryParse_AnythingElse_ReturnsFalse(string text)
    {
        UtcInstantParser.TryParse(text, out _).ShouldBeFalse();
    }

    [Theory]
    [InlineData("2027-01-12T02:00:00.Z")]      // a dot with no digits after it
    [InlineData("2027-01-12T02:00:00.+07:00")]
    public void TryParse_DotWithoutFractionDigits_PinsTheCurrentBehaviour(string text)
    {
        // Pinned from the real behaviour (see the spec 010 sentence about fractions): decided in the assertion below.
        UtcInstantParser.TryParse(text, out _).ShouldBe(DotWithoutDigitsIsAccepted);
    }

    private const bool DotWithoutDigitsIsAccepted = true;
}
