using Keyloop.Scheduler.Domain.Common;
using Keyloop.Scheduler.Domain.Entities;
using Shouldly;

namespace Keyloop.Scheduler.Domain.Tests.Entities;

public sealed class DealershipTests
{
    private static readonly Guid ValidId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly TimeOnly Open = new(8, 0);
    private static readonly TimeOnly Close = new(17, 0);

    [Fact]
    public void Constructor_WithValidArguments_InitializesPropertiesAndAuditMetadata()
    {
        var createdAt = new DateTimeOffset(2026, 12, 1, 7, 0, 0, TimeSpan.FromHours(7));
        var updatedAt = new DateTimeOffset(2026, 12, 2, 9, 30, 0, TimeSpan.FromHours(7));

        var dealership = new Dealership(
            ValidId,
            "  Saigon Central Motors  ",
            "  123 Le Loi, District 1  ",
            "  Asia/Ho_Chi_Minh  ",
            Open,
            Close,
            createdAt,
            isActive: false,
            updatedAtUtc: updatedAt,
            createdBy: "  system-seed  ",
            updatedBy: "  ops-user  ");

        dealership.Id.ShouldBe(ValidId);
        dealership.Name.ShouldBe("Saigon Central Motors");
        dealership.Address.ShouldBe("123 Le Loi, District 1");
        dealership.TimeZone.ShouldBe("Asia/Ho_Chi_Minh");
        dealership.OpenTime.ShouldBe(Open);
        dealership.CloseTime.ShouldBe(Close);
        dealership.IsActive.ShouldBeFalse();
        dealership.CreatedAtUtc.ShouldBe(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
        dealership.CreatedAtUtc.Offset.ShouldBe(TimeSpan.Zero);
        dealership.UpdatedAtUtc.ShouldBe(new DateTimeOffset(2026, 12, 2, 2, 30, 0, TimeSpan.Zero));
        dealership.UpdatedAtUtc.Offset.ShouldBe(TimeSpan.Zero);
        dealership.CreatedBy.ShouldBe("system-seed");
        dealership.UpdatedBy.ShouldBe("ops-user");
    }

    [Fact]
    public void Constructor_WithoutUpdatedAt_DefaultsUpdatedAtToCreatedAt()
    {
        var createdAt = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

        var dealership = new Dealership(ValidId, "A", "B", "Europe/London", Open, Close, createdAt);

        dealership.IsActive.ShouldBeTrue();
        dealership.UpdatedAtUtc.ShouldBe(createdAt);
        dealership.CreatedBy.ShouldBeNull();
        dealership.UpdatedBy.ShouldBeNull();
    }

    [Fact]
    public void Constructor_WithEmptyId_Throws()
    {
        Should.Throw<ArgumentException>(() =>
            new Dealership(Guid.Empty, "A", "B", "Europe/London", Open, Close, DateTimeOffset.UnixEpoch));
    }

    [Theory]
    [InlineData("", "B", "Europe/London")]
    [InlineData("A", " ", "Europe/London")]
    [InlineData("A", "B", "")]
    public void Constructor_WithBlankText_Throws(string name, string address, string timeZone)
    {
        Should.Throw<ArgumentException>(() =>
            new Dealership(ValidId, name, address, timeZone, Open, Close, DateTimeOffset.UnixEpoch));
    }

    [Theory]
    [InlineData("Mars/Olympus_Mons")]
    [InlineData("Not A Zone")]
    [InlineData("Asia/Saigon_Typo")]
    [InlineData("../../etc/passwd")]
    public void Constructor_WithUnknownIanaTimeZone_ThrowsAClearError(string timeZone)
    {
        var thrown = Should.Throw<ArgumentException>(() =>
            new Dealership(ValidId, "A", "B", timeZone, Open, Close, DateTimeOffset.UnixEpoch));

        thrown.ParamName.ShouldBe("timeZone");
        thrown.Message.ShouldContain("IANA");
    }

    [Theory]
    [InlineData("UTC")]
    [InlineData("Europe/London")]
    [InlineData("Asia/Ho_Chi_Minh")]
    [InlineData("Asia/Kathmandu")]
    public void Constructor_WithKnownIanaTimeZone_IsAccepted(string timeZone)
    {
        var dealership = new Dealership(ValidId, "A", "B", timeZone, Open, Close, DateTimeOffset.UnixEpoch);

        dealership.TimeZone.ShouldBe(timeZone);
    }

    [Theory]
    [InlineData(17, 0, 17, 0)]
    [InlineData(17, 0, 8, 0)]
    public void Constructor_WhenCloseTimeIsNotAfterOpenTime_Throws(int openHour, int openMinute, int closeHour, int closeMinute)
    {
        Should.Throw<ArgumentException>(() =>
            new Dealership(
                ValidId,
                "A",
                "B",
                "Europe/London",
                new TimeOnly(openHour, openMinute),
                new TimeOnly(closeHour, closeMinute),
                DateTimeOffset.UnixEpoch));
    }

    [Fact]
    public void Constructor_WhenUpdatedAtIsBeforeCreatedAt_Throws()
    {
        var createdAt = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

        Should.Throw<ArgumentException>(() =>
            new Dealership(ValidId, "A", "B", "Europe/London", Open, Close, createdAt, updatedAtUtc: createdAt.AddSeconds(-1)));
    }

    [Fact]
    public void CreateNew_WithIncreasingTimestamps_GeneratesVersion7UuidsOrderedMonotonically()
    {
        DateTimeOffset[] timestamps =
        [
            new(2026, 12, 1, 0, 0, 0, 0, TimeSpan.Zero),
            new(2026, 12, 1, 0, 0, 0, 1, TimeSpan.Zero),
            new(2026, 12, 1, 0, 0, 1, 0, TimeSpan.Zero),
            new(7000, 1, 1, 0, 0, 0, 0, TimeSpan.Zero),
        ];

        var dealerships = timestamps
            .Select(ts => Dealership.CreateNew("A", "B", "Europe/London", Open, Close, createdAtUtc: ts, createdBy: "tester"))
            .ToList();

        dealerships.ShouldAllBe(d => d.Id.Version == 7);
        for (var i = 1; i < dealerships.Count; i++)
        {
            RfcUuidComparer.Instance.Compare(dealerships[i - 1].Id, dealerships[i].Id).ShouldBeLessThan(0);
        }

        dealerships[^1].Id.ToByteArray(bigEndian: true)[0].ShouldBe((byte)0x90);
        dealerships[0].CreatedAtUtc.ShouldBe(timestamps[0]);
        dealerships[0].UpdatedAtUtc.ShouldBe(timestamps[0]);
        dealerships[0].CreatedBy.ShouldBe("tester");
        dealerships[0].UpdatedBy.ShouldBe("tester");
        dealerships[0].IsActive.ShouldBeTrue();
    }

    [Fact]
    public void CreateNew_TakesTheCreationTimeAsARequiredParameter_SoTheDomainNeverReadsTheSystemClock()
    {
        var parameter = typeof(Dealership).GetMethod(nameof(Dealership.CreateNew))!
            .GetParameters()
            .Single(p => p.Name == "createdAtUtc");

        parameter.ParameterType.ShouldBe(typeof(DateTimeOffset)); // a nullable one would fall back to DateTimeOffset.UtcNow
        parameter.IsOptional.ShouldBeFalse();
    }

    [Fact]
    public void RfcUuidComparer_WithHighBitUuids_OrdersUnsignedBigEndianBytes()
    {
        Guid[] ascendingRfcOrder =
        [
            Guid.Parse("00000000-0000-7000-8000-000000000000"),
            Guid.Parse("7fffffff-ffff-7fff-8000-000000000000"),
            Guid.Parse("80000000-0000-7000-8000-000000000000"),
            Guid.Parse("ffffffff-ffff-7fff-8000-000000000000"),
        ];

        var shuffled = new[] { ascendingRfcOrder[3], ascendingRfcOrder[1], ascendingRfcOrder[0], ascendingRfcOrder[2] };

        shuffled.OrderBy(g => g, RfcUuidComparer.Instance).ShouldBe(ascendingRfcOrder);
        RfcUuidComparer.Instance.Compare(ascendingRfcOrder[1], ascendingRfcOrder[2]).ShouldBeLessThan(0);
        RfcUuidComparer.Instance.Compare(ascendingRfcOrder[2], ascendingRfcOrder[2]).ShouldBe(0);
    }
}
