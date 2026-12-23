using Keyloop.Scheduler.Application.Abstractions.Repositories;
using Keyloop.Scheduler.Infrastructure.Persistence;
using Keyloop.Scheduler.Infrastructure.Persistence.Postgres;
using Microsoft.EntityFrameworkCore;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Postgres;

/// <summary>Review finding C-2: <c>Guid.CompareTo</c> inside a LINQ query must become a real SQL comparison with the same order as .NET.</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class PostgresPagingTests
{
    private readonly PostgresFixture _postgres;

    public PostgresPagingTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    [Fact]
    public async Task ListPageAsync_WithRandomIds_PagesThroughEveryRowOnceInTheOrderDotNetSortsGuids()
    {
        var connectionString = await _postgres.CreateDatabaseAsync(seed: false);
        var options = new DbContextOptionsBuilder<SchedulerDbContext>().UseNpgsql(connectionString).Options;
        var ids = Enumerable.Range(0, 40).Select(_ => Guid.NewGuid()).ToList();
        await using (var setup = new SchedulerDbContext(options))
        {
            setup.Dealerships.AddRange(ids.Select(id => new DealershipRow
            {
                Id = id, Name = "D " + id, Address = "A", TimeZone = "UTC", OpenTime = new TimeOnly(8, 0), CloseTime = new TimeOnly(17, 0),
                IsActive = true, CreatedAtUtc = DateTimeOffset.UnixEpoch, UpdatedAtUtc = DateTimeOffset.UnixEpoch,
            }));
            await setup.SaveChangesAsync();
        }

        await using var db = new SchedulerDbContext(options);
        IDealershipRepository repository = new PostgresDealershipRepository(db);
        var paged = new List<Guid>();
        Guid? after = null;
        while (true)
        {
            var page = await repository.ListPageAsync(7, after, isActive: null);
            if (page.Count == 0)
            {
                break;
            }

            paged.AddRange(page.Select(d => d.Id));
            after = page[^1].Id;
        }

        // Same rows, each once, strictly increasing, and the order is the one Guid.CompareTo gives in .NET (what the
        // in-memory store uses), so a cursor means the same thing in both stores.
        paged.Count.ShouldBe(ids.Count);
        paged.ShouldBe(ids.OrderBy(id => id).ToList());
    }
}
