using Keyloop.Scheduler.Application.Abstractions.Repositories;
using Keyloop.Scheduler.Application.Lookups;
using Keyloop.Scheduler.Domain.Entities;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Application.Lookups;

public sealed class ListCustomerVehiclesQueryHandlerTests
{
    private static readonly Guid CustomerId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid VehicleId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    [Fact]
    public async Task HandleAsync_AsksRepositoryForTheRequestedCustomerAndMapsEveryPublicField()
    {
        var repository = new StubVehicleRepository(new Vehicle(VehicleId, CustomerId, "KLTEST00000000001", "Toyota", "Camry", 2021));
        var handler = new ListCustomerVehiclesQueryHandler(new StubCustomerRepository(CustomerId), repository);

        var result = await handler.HandleAsync(new ListCustomerVehiclesQuery(CustomerId));

        result.IsSuccess.ShouldBeTrue();
        repository.LastCustomerId.ShouldBe(CustomerId);
        result.Value.ShouldHaveSingleItem()
            .ShouldBe(new VehicleDto(VehicleId, "KLTEST00000000001", "Toyota", "Camry", 2021));
    }

    [Fact]
    public async Task HandleAsync_WithNoVehicles_ReturnsEmptyList()
    {
        var handler = new ListCustomerVehiclesQueryHandler(new StubCustomerRepository(CustomerId), new StubVehicleRepository());

        var result = await handler.HandleAsync(new ListCustomerVehiclesQuery(CustomerId));

        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBeEmpty();
    }

    private sealed class StubCustomerRepository(Guid knownId) : IReadRepository<Customer, Guid>
    {
        public Task<Customer?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(id == knownId ? new Customer(knownId, "C", "c@example.com", "1") : null);

        public Task<IReadOnlyList<Customer>> ListAllAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Customer>>([]);
    }

    private sealed class StubVehicleRepository : IVehicleRepository
    {
        private readonly IReadOnlyList<Vehicle> _items;

        public StubVehicleRepository(params Vehicle[] items)
        {
            _items = items;
        }

        public Guid? LastCustomerId { get; private set; }

        public Task<IReadOnlyList<Vehicle>> ListByCustomerAsync(Guid customerId, CancellationToken ct = default)
        {
            LastCustomerId = customerId;
            return Task.FromResult(_items);
        }

        public Task<Vehicle?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(_items.FirstOrDefault(v => v.Id == id));

        public Task<IReadOnlyList<Vehicle>> ListAllAsync(CancellationToken ct = default) =>
            Task.FromResult(_items);
    }
}
