using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Infrastructure.Mock;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Infrastructure;

public sealed class InMemoryVehicleRepositoryTests
{
    private static readonly Guid CustomerA = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid CustomerB = Guid.Parse("22222222-2222-2222-2222-222222222223");

    private static Vehicle Car(string id, Guid customerId, string vin) =>
        new(Guid.Parse(id), customerId, vin, "Make", "Model", 2020);

    private static InMemoryVehicleRepository RepositoryWith(params Vehicle[] vehicles) =>
        new(new InMemorySchedulerStore([], vehicles: vehicles));

    [Fact]
    public async Task ListByCustomerAsync_ReturnsOnlyThatCustomersVehiclesOrderedById()
    {
        var repository = RepositoryWith(
            Car("33333333-3333-3333-3333-333333333335", CustomerA, "KLTEST00000000003"),
            Car("33333333-3333-3333-3333-333333333336", CustomerB, "KLTEST00000000004"),
            Car("33333333-3333-3333-3333-333333333333", CustomerA, "KLTEST00000000001"));

        var vehicles = await repository.ListByCustomerAsync(CustomerA);

        vehicles.Select(v => v.Id).ShouldBe(
        [
            Guid.Parse("33333333-3333-3333-3333-333333333333"),
            Guid.Parse("33333333-3333-3333-3333-333333333335"),
        ]);
    }

    [Fact]
    public async Task ListByCustomerAsync_UnknownCustomer_ReturnsEmpty()
    {
        var repository = RepositoryWith(Car("33333333-3333-3333-3333-333333333333", CustomerA, "KLTEST00000000001"));

        var vehicles = await repository.ListByCustomerAsync(Guid.Parse("99999999-9999-9999-9999-999999999999"));

        vehicles.ShouldBeEmpty();
    }

    [Fact]
    public async Task ListByCustomerAsync_WithDefaultSeed_SplitsVehiclesBetweenTheTwoSeededCustomers()
    {
        var repository = new InMemoryVehicleRepository(new InMemorySchedulerStore());

        (await repository.ListByCustomerAsync(CustomerA)).Count.ShouldBe(2);
        (await repository.ListByCustomerAsync(CustomerB)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task ServiceTypeRepository_WithDefaultSeed_ListsTheFourSeededServiceTypes()
    {
        var repository = new InMemoryServiceTypeRepository(new InMemorySchedulerStore());

        (await repository.ListAllAsync()).Count.ShouldBe(4);
    }
}
