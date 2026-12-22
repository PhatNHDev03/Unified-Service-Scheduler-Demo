using Keyloop.Scheduler.Application.Lookups;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Errors;
using Keyloop.Scheduler.Infrastructure.Mock;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Application.Lookups;

/// <summary>HLD §7: an unknown customer is a 404, an existing customer without vehicles is an empty list.</summary>
public sealed class ListCustomerVehiclesUnknownCustomerTests
{
    private static readonly Guid CustomerId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static ListCustomerVehiclesQueryHandler Handler(InMemorySchedulerStore store) =>
        new(new InMemoryCustomerRepository(store), new InMemoryVehicleRepository(store));

    private static Dealership AnyDealership() =>
        new(Guid.NewGuid(), "D", "A", "Europe/London", new TimeOnly(8, 0), new TimeOnly(17, 0), DateTimeOffset.UnixEpoch);

    [Fact]
    public async Task HandleAsync_UnknownCustomer_FailsWithCustomerNotFound()
    {
        var handler = Handler(new InMemorySchedulerStore([AnyDealership()]));

        var result = await handler.HandleAsync(new ListCustomerVehiclesQuery(CustomerId));

        result.IsSuccess.ShouldBeFalse();
        result.Error!.Code.ShouldBe("customer_not_found");
        result.Error.Kind.ShouldBe(ErrorKind.NotFound);
    }

    [Fact]
    public async Task HandleAsync_ExistingCustomerWithoutVehicles_SucceedsWithAnEmptyList()
    {
        var store = new InMemorySchedulerStore([AnyDealership()], customers: [new Customer(CustomerId, "C", "c@example.com", "1")]);

        var result = await Handler(store).HandleAsync(new ListCustomerVehiclesQuery(CustomerId));

        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBeEmpty();
    }
}
