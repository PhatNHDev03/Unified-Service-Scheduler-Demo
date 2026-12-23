using Keyloop.Scheduler.Application.Appointments;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Application.Appointments;

public sealed class BookingRequestHashTests
{
    private static readonly Guid A = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid B = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid C = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid D = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly DateTimeOffset Start = new(2027, 1, 12, 2, 0, 0, TimeSpan.Zero);

    private static BookAppointmentCommand Command(
        Guid? dealership = null, Guid? customer = null, Guid? vehicle = null, Guid? service = null, DateTimeOffset? start = null, string? key = null) =>
        new(dealership ?? A, customer ?? B, vehicle ?? C, service ?? D, start ?? Start, key);

    [Fact]
    public void Compute_SamePayload_IsEqual() =>
        BookingRequestHash.Compute(Command()).ShouldBe(BookingRequestHash.Compute(Command()));

    [Fact]
    public void Compute_SameInstantInAnotherOffset_IsEqual() =>
        BookingRequestHash.Compute(Command(start: new DateTimeOffset(2027, 1, 12, 9, 0, 0, TimeSpan.FromHours(7))))
            .ShouldBe(BookingRequestHash.Compute(Command()));

    [Fact]
    public void Compute_TheKeyItselfIsNotPartOfThePayload() =>
        BookingRequestHash.Compute(Command(key: "abc")).ShouldBe(BookingRequestHash.Compute(Command(key: "xyz")));

    [Fact]
    public void Compute_AnyFieldChange_ChangesTheHash()
    {
        var baseline = BookingRequestHash.Compute(Command());
        var others = new[]
        {
            Command(dealership: D), Command(customer: A), Command(vehicle: A), Command(service: A),
            Command(start: Start.AddMinutes(15)),
        };

        others.Select(BookingRequestHash.Compute).ShouldAllBe(h => h != baseline);
        others.Select(BookingRequestHash.Compute).Distinct().Count().ShouldBe(others.Length);
    }

    [Fact]
    public void Compute_IsA64CharLowercaseHexSha256()
    {
        var hash = BookingRequestHash.Compute(Command());

        hash.Length.ShouldBe(64);
        hash.ShouldBe(hash.ToLowerInvariant());
        hash.ShouldAllBe(c => Uri.IsHexDigit(c));
    }
}
