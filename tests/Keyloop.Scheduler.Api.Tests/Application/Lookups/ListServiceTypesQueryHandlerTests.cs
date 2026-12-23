using Keyloop.Scheduler.Application.Abstractions.Repositories;
using Keyloop.Scheduler.Application.Lookups;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Enums;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Application.Lookups;

public sealed class ListServiceTypesQueryHandlerTests
{
    private static readonly Guid SkillId = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid Low = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid High = Guid.Parse("44444444-4444-4444-4444-444444444447");

    [Fact]
    public async Task HandleAsync_MapsEveryPublicField()
    {
        var handler = new ListServiceTypesQueryHandler(
            new StubServiceTypeRepository(new ServiceType(Low, "Brake Service", 90, SkillId, BayType.Lift)));

        var result = await handler.HandleAsync(new ListServiceTypesQuery());

        result.IsSuccess.ShouldBeTrue();
        var item = result.Value.ShouldHaveSingleItem();
        item.ShouldBe(new ServiceTypeDto(Low, "Brake Service", 90, BayType.Lift));
    }

    [Fact]
    public async Task HandleAsync_OrdersByIdRegardlessOfRepositoryOrder()
    {
        var handler = new ListServiceTypesQueryHandler(new StubServiceTypeRepository(
            new ServiceType(High, "B", 60, SkillId, BayType.EV),
            new ServiceType(Low, "A", 30, SkillId, BayType.General)));

        var result = await handler.HandleAsync(new ListServiceTypesQuery());

        result.Value.Select(t => t.Id).ShouldBe([Low, High]);
    }

    [Fact]
    public async Task HandleAsync_WithNoServiceTypes_ReturnsEmptyList()
    {
        var handler = new ListServiceTypesQueryHandler(new StubServiceTypeRepository());

        var result = await handler.HandleAsync(new ListServiceTypesQuery());

        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBeEmpty();
    }

    private sealed class StubServiceTypeRepository : IReadRepository<ServiceType, Guid>
    {
        private readonly IReadOnlyList<ServiceType> _items;

        public StubServiceTypeRepository(params ServiceType[] items)
        {
            _items = items;
        }

        public Task<ServiceType?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(_items.FirstOrDefault(t => t.Id == id));

        public Task<IReadOnlyList<ServiceType>> ListAllAsync(CancellationToken ct = default) =>
            Task.FromResult(_items);
    }
}
