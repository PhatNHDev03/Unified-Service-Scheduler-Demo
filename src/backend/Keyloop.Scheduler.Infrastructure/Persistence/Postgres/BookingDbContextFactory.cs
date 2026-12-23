using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Keyloop.Scheduler.Infrastructure.Persistence.Postgres;

/// <summary>
/// The contexts of booking attempts, and only those (review finding C-11). A refused statement here is usually a lost race
/// (<c>23P01</c>, <c>40P01</c>, <c>55P03</c>), a normal business outcome that EF Core would report twice at Error
/// ("Failed executing DbCommand" and "An exception occurred ... while saving changes"). Both events are lowered to Debug.
/// EF Core cannot filter them by error code, so a real failure inside a booking is lowered too: it still leaves the session
/// as an exception, and the Api's exception handler logs that at Error with the cause. Every other context is unchanged.
/// </summary>
public sealed class BookingDbContextFactory : IDbContextFactory<SchedulerDbContext>
{
    private readonly DbContextOptions<SchedulerDbContext> _options;

    public BookingDbContextFactory(DbContextOptions<SchedulerDbContext> options)
    {
        _options = new DbContextOptionsBuilder<SchedulerDbContext>(options)
            .ConfigureWarnings(w => w.Log(
                (RelationalEventId.CommandError, LogLevel.Debug),
                (CoreEventId.SaveChangesFailed, LogLevel.Debug)))
            .Options;
    }

    public SchedulerDbContext CreateDbContext() => new(_options);
}
