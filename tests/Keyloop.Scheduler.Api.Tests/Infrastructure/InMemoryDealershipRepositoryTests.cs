using Keyloop.Scheduler.Api.Extensions;
using Keyloop.Scheduler.Application.Abstractions.Messaging;
using Keyloop.Scheduler.Application.Abstractions.Repositories;
using Keyloop.Scheduler.Application.Common.Pagination;
using Keyloop.Scheduler.Application.Lookups;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Infrastructure;
using Keyloop.Scheduler.Infrastructure.Mock;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Infrastructure;

public sealed class InMemoryDealershipRepositoryTests
{
    private static readonly Guid SaigonId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid LondonId = Guid.Parse("11111111-1111-1111-1111-111111111112");
    private static readonly Guid LowId = Guid.Parse("00000000-0000-7000-8000-000000000000");
    private static readonly Guid HighId = Guid.Parse("ffffffff-ffff-7fff-8000-000000000000");
    private static readonly Guid MidHighBitId = Guid.Parse("80000000-0000-7000-8000-000000000000");

    [Fact]
    public async Task ServiceContainer_ResolvesDealershipRepositoryAndQueryHandler_ReturnsSeededCatalogInBigEndianOrder()
    {
        var services = new ServiceCollection();
        services.AddInfrastructure();
        services.AddApplicationServices();
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();

        var repository = scope.ServiceProvider.GetRequiredService<IDealershipRepository>();
        var readRepository = scope.ServiceProvider.GetRequiredService<IReadRepository<Dealership, Guid>>();
        var handler = scope.ServiceProvider
            .GetRequiredService<IQueryHandler<ListDealershipsQuery, CursorPagedResult<DealershipDto>>>();

        readRepository.ShouldBeSameAs(repository);

        var all = await repository.ListPageAsync(take: 10, afterId: null, isActive: null);
        all.Select(d => d.Id).ShouldBe([SaigonId, LondonId]);
        all[0].Name.ShouldBe("Saigon Central Motors");
        all[0].Address.ShouldBe("123 Le Loi, District 1, Ho Chi Minh City, Vietnam");
        all[0].TimeZone.ShouldBe("Asia/Ho_Chi_Minh");
        all[0].OpenTime.ShouldBe(new TimeOnly(8, 0));
        all[0].CloseTime.ShouldBe(new TimeOnly(17, 0));
        all[0].CreatedBy.ShouldBe("system-seed");
        all[0].UpdatedBy.ShouldBe("system-seed");
        all[0].CreatedAtUtc.ShouldBe(MockSeedData.SeedTimestampUtc);
        all[1].Name.ShouldBe("London West Auto");
        all[1].TimeZone.ShouldBe("Europe/London");
        all[1].OpenTime.ShouldBe(new TimeOnly(8, 30));
        all[1].CloseTime.ShouldBe(new TimeOnly(17, 30));

        (await repository.ListPageAsync(10, null, isActive: true)).Count.ShouldBe(2);
        (await repository.ListPageAsync(10, null, isActive: false)).Count.ShouldBe(0);
        (await repository.ListPageAsync(10, afterId: SaigonId, null)).Select(d => d.Id).ShouldBe([LondonId]);
        (await repository.ListPageAsync(10, afterId: LondonId, null)).ShouldBeEmpty();

        var page = await handler.HandleAsync(new ListDealershipsQuery(Limit: 1));
        page.Value.Items.Select(i => i.Id).ShouldBe([SaigonId]);
        page.Value.NextCursor.ShouldBe("EREREREREREREREREREREQ");
    }

    [Fact]
    public void AddInfrastructure_WhenStoreAlreadyRegistered_KeepsExistingStore()
    {
        var customStore = new InMemorySchedulerStore([]);
        var services = new ServiceCollection();
        services.AddSingleton(customStore);

        services.AddInfrastructure();

        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<InMemorySchedulerStore>().ShouldBeSameAs(customStore);
    }

    [Fact]
    public async Task ListPageAsync_WithUnorderedHighBitIds_ReturnsUnsignedBigEndianAscendingOrder()
    {
        var repository = CreateRepository(Create(HighId), Create(LowId), Create(MidHighBitId));

        var page = await repository.ListPageAsync(take: 10, afterId: null, isActive: null);

        page.Select(d => d.Id).ShouldBe([LowId, MidHighBitId, HighId]);
    }

    [Fact]
    public async Task ListPageAsync_WithAfterIdAndTake_SeeksStrictlyAfterCursorAndLimitsResults()
    {
        var repository = CreateRepository(Create(HighId), Create(LowId), Create(MidHighBitId));

        var afterLow = await repository.ListPageAsync(take: 1, afterId: LowId, isActive: null);
        var afterMid = await repository.ListPageAsync(take: 10, afterId: MidHighBitId, isActive: null);
        var afterHigh = await repository.ListPageAsync(take: 10, afterId: HighId, isActive: null);

        afterLow.Select(d => d.Id).ShouldBe([MidHighBitId]);
        afterMid.Select(d => d.Id).ShouldBe([HighId]);
        afterHigh.ShouldBeEmpty();
    }

    [Fact]
    public async Task ListPageAsync_WithIsActiveFilter_AppliesFilterBeforeSeekAndTake()
    {
        var repository = CreateRepository(
            Create(LowId, isActive: true),
            Create(MidHighBitId, isActive: false),
            Create(HighId, isActive: true));

        (await repository.ListPageAsync(10, null, isActive: true)).Select(d => d.Id).ShouldBe([LowId, HighId]);
        (await repository.ListPageAsync(10, null, isActive: false)).Select(d => d.Id).ShouldBe([MidHighBitId]);
        (await repository.ListPageAsync(10, null, isActive: null)).Count.ShouldBe(3);
        (await repository.ListPageAsync(1, afterId: LowId, isActive: true)).Select(d => d.Id).ShouldBe([HighId]);
    }

    [Fact]
    public async Task GetByIdAndListAll_WithKnownAndUnknownIds_ReturnExpectedEntities()
    {
        var repository = CreateRepository(Create(HighId), Create(LowId));

        (await repository.GetByIdAsync(LowId))!.Id.ShouldBe(LowId);
        (await repository.GetByIdAsync(SaigonId)).ShouldBeNull();
        (await repository.ListAllAsync()).Count.ShouldBe(2);
    }

    private static InMemoryDealershipRepository CreateRepository(params Dealership[] dealerships) =>
        new(new InMemorySchedulerStore(dealerships));

    private static Dealership Create(Guid id, bool isActive = true) =>
        new(id, "Name", "Address", "Europe/London", new TimeOnly(8, 0), new TimeOnly(17, 0),
            MockSeedData.SeedTimestampUtc, isActive);
}
