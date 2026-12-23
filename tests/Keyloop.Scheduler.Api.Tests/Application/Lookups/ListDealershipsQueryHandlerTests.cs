using Keyloop.Scheduler.Application.Abstractions.Repositories;
using Keyloop.Scheduler.Application.Common.Pagination;
using Keyloop.Scheduler.Application.Lookups;
using Keyloop.Scheduler.Domain.Common;
using Keyloop.Scheduler.Domain.Entities;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Application.Lookups;

public sealed class ListDealershipsQueryHandlerTests
{
    private static readonly Guid FirstId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid SecondId = Guid.Parse("11111111-1111-1111-1111-111111111112");
    private static readonly DateTimeOffset Seeded = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void DealershipCursor_EncodeAndTryDecode_RoundTripsExactGuidWithoutPadding()
    {
        var cursor = DealershipCursor.Encode(FirstId);

        cursor.ShouldBe("EREREREREREREREREREREQ");
        cursor.Length.ShouldBe(22);
        cursor.ShouldNotContain("=");
        cursor.ShouldNotContain("+");
        cursor.ShouldNotContain("/");

        var highBitId = Guid.Parse("ffffffff-fffe-7fff-8000-0000000000fb");
        var highBitCursor = DealershipCursor.Encode(highBitId);
        highBitCursor.ShouldNotContain("+");
        highBitCursor.ShouldNotContain("/");

        DealershipCursor.TryDecode(cursor, out var decoded).ShouldBeTrue();
        decoded.ShouldBe(FirstId);
        DealershipCursor.TryDecode(highBitCursor, out var decodedHighBit).ShouldBeTrue();
        decodedHighBit.ShouldBe(highBitId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not base64url!")]
    [InlineData("EREREREREREREREREREREQQQ")]
    [InlineData("ERERERERERERERERERERERERERERERERERERERERERE")]
    [InlineData("AAAA")]
    public void DealershipCursor_TryDecode_WithMalformedCursor_ReturnsFalse(string? cursor)
    {
        DealershipCursor.TryDecode(cursor, out _).ShouldBeFalse();
    }

    [Fact]
    public async Task HandleAsync_WithLimitOne_AppliesLookaheadAndReturnsNextCursorThenFinalPage()
    {
        var repository = new StubDealershipRepository(Create(FirstId, "Saigon"), Create(SecondId, "London"));
        var handler = new ListDealershipsQueryHandler(repository);

        var page1 = await handler.HandleAsync(new ListDealershipsQuery(Limit: 1));

        page1.IsSuccess.ShouldBeTrue();
        repository.LastTake.ShouldBe(2);
        repository.LastAfterId.ShouldBeNull();
        page1.Value.Items.Select(i => i.Id).ShouldBe([FirstId]);
        page1.Value.HasMore.ShouldBeTrue();
        page1.Value.NextCursor.ShouldBe("EREREREREREREREREREREQ");

        var page2 = await handler.HandleAsync(new ListDealershipsQuery(Limit: 1, Cursor: page1.Value.NextCursor));

        repository.LastAfterId.ShouldBe(FirstId);
        page2.Value.Items.Select(i => i.Id).ShouldBe([SecondId]);
        page2.Value.HasMore.ShouldBeFalse();
        page2.Value.NextCursor.ShouldBeNull();
    }

    [Fact]
    public async Task HandleAsync_WhenRepositoryIsEmpty_ReturnsEmptyItemsNullCursorAndHasMoreFalse()
    {
        var handler = new ListDealershipsQueryHandler(new StubDealershipRepository());

        var result = await handler.HandleAsync(new ListDealershipsQuery());

        result.IsSuccess.ShouldBeTrue();
        result.Value.Items.Count.ShouldBe(0);
        result.Value.NextCursor.ShouldBeNull();
        result.Value.HasMore.ShouldBeFalse();
    }

    [Theory]
    [InlineData(1000, 101)]
    [InlineData(100, 101)]
    [InlineData(20, 21)]
    [InlineData(0, 2)]
    [InlineData(-5, 2)]
    public async Task HandleAsync_WithLimit_ClampsToValidRangeBeforeLookahead(int limit, int expectedTake)
    {
        var repository = new StubDealershipRepository();
        var handler = new ListDealershipsQueryHandler(repository);

        await handler.HandleAsync(new ListDealershipsQuery(Limit: limit));

        repository.LastTake.ShouldBe(expectedTake);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public async Task HandleAsync_WithIsActive_PassesFilterToRepository(bool? isActive)
    {
        var repository = new StubDealershipRepository();
        var handler = new ListDealershipsQueryHandler(repository);

        await handler.HandleAsync(new ListDealershipsQuery(IsActive: isActive));

        repository.LastIsActive.ShouldBe(isActive);
    }

    [Fact]
    public async Task HandleAsync_WithDealership_ProjectsOnlyPublicFields()
    {
        var entity = new Dealership(
            FirstId, "Saigon", "123 Le Loi", "Asia/Ho_Chi_Minh", new TimeOnly(8, 0), new TimeOnly(17, 0),
            Seeded, isActive: false, updatedAtUtc: Seeded.AddHours(1), createdBy: "system-seed", updatedBy: "ops");
        var handler = new ListDealershipsQueryHandler(new StubDealershipRepository(entity));

        var result = await handler.HandleAsync(new ListDealershipsQuery());

        result.Value.Items.ShouldBe(
        [
            new DealershipDto(
                FirstId, "Saigon", "123 Le Loi", "Asia/Ho_Chi_Minh", new TimeOnly(8, 0), new TimeOnly(17, 0),
                false, Seeded, Seeded.AddHours(1)),
        ]);
        typeof(DealershipDto).GetProperties().Select(p => p.Name).ShouldNotContain("CreatedBy");
        typeof(DealershipDto).GetProperties().Select(p => p.Name).ShouldNotContain("UpdatedBy");
    }

    private static Dealership Create(Guid id, string name) =>
        new(id, name, "Address", "Europe/London", new TimeOnly(8, 0), new TimeOnly(17, 0), Seeded);

    private sealed class StubDealershipRepository(params Dealership[] rows) : IDealershipRepository
    {
        public int? LastTake { get; private set; }

        public Guid? LastAfterId { get; private set; }

        public bool? LastIsActive { get; private set; }

        public Task<IReadOnlyList<Dealership>> ListPageAsync(
            int take, Guid? afterId, bool? isActive, CancellationToken ct = default)
        {
            LastTake = take;
            LastAfterId = afterId;
            LastIsActive = isActive;

            IReadOnlyList<Dealership> page = rows
                .Where(d => afterId is null || RfcUuidComparer.Instance.Compare(d.Id, afterId.Value) > 0)
                .OrderBy(d => d.Id, RfcUuidComparer.Instance)
                .Take(take)
                .ToList();
            return Task.FromResult(page);
        }

        public Task<Dealership?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Dealership>> ListAllAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
