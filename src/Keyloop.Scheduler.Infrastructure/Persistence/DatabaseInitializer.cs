using System.Linq.Expressions;
using Keyloop.Scheduler.Infrastructure.Mock;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Keyloop.Scheduler.Infrastructure.Persistence;

/// <summary>
/// Applies the migrations and, on request, makes sure the deterministic demo data is there (same ids as the in-memory seed).
/// The seed is added per row id: a row that already exists is left exactly as it is (a developer may have edited it), a row that is
/// missing is inserted. So a database seeded by an older release also receives rows the seed gained later, for example the two
/// General-only technicians of spec 011 (review finding 001-10), and a second start never fails or duplicates anything.
/// A row that was seeded and then deleted on purpose comes back at the next Development start: this is demo data, not user data.
/// Several instances may start at once (review finding P-10): a PostgreSQL advisory lock lets one at a time do all of this.
/// </summary>
public sealed class DatabaseInitializer
{
    /// <summary>Any fixed number: advisory locks are per database and nothing else here uses one.</summary>
    public const long StartupLockKey = 7_215_001;

    /// <summary>How long one statement may take here, waiting for another instance to finish included.</summary>
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromMinutes(5);

    private readonly IDbContextFactory<SchedulerDbContext> _factory;

    public DatabaseInitializer(IDbContextFactory<SchedulerDbContext> factory)
    {
        _factory = factory;
    }

    public async Task InitializeAsync(bool seed, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        db.Database.SetCommandTimeout(CommandTimeout);

        // The lock lives in the database, so the database has to exist before it can be taken.
        await EnsureDatabaseExistsAsync(db, ct);

        // Opened by hand so that the lock, the migrations and the seed all use this one connection.
        await db.Database.OpenConnectionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_lock({StartupLockKey})", ct);
        try
        {
            await db.Database.MigrateAsync(ct);
            if (seed)
            {
                await SeedAsync(db, ct);
            }
        }
        finally
        {
            await ReleaseStartupLockAsync(db);
        }
    }

    private static async Task ReleaseStartupLockAsync(SchedulerDbContext db)
    {
        try
        {
            // Explicit: the connection goes back to the pool and would otherwise keep the lock until it is used again.
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_unlock({StartupLockKey})", CancellationToken.None);
        }
        catch (Exception)
        {
            // Swallowed on purpose: this runs in a finally, and throwing here would replace the error that ended the start.
            // Nothing stays locked: a dead connection has released its locks, and the pool resets a live one before reuse.
        }
    }

    private static async Task EnsureDatabaseExistsAsync(SchedulerDbContext db, CancellationToken ct)
    {
        var database = db.GetService<IRelationalDatabaseCreator>();
        if (await database.ExistsAsync(ct))
        {
            return;
        }

        try
        {
            await database.CreateAsync(ct);
        }
        catch (PostgresException e) when (e.SqlState is PostgresErrorCodes.DuplicateDatabase or PostgresErrorCodes.UniqueViolation)
        {
            // Another instance created it between the two calls.
        }
    }

    private static async Task SeedAsync(SchedulerDbContext db, CancellationToken ct)
    {
        // Parents before children, one transaction: either everything missing is added or nothing is.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        await AddMissingAsync(db.Dealerships, MockSeedData.CreateDealerships().Select(d => d.ToRow()), r => r.Id, ct);
        await AddMissingAsync(db.Skills, MockSeedData.CreateSkills().Select(s => s.ToRow()), r => r.Id, ct);
        await AddMissingAsync(db.Customers, MockSeedData.CreateCustomers().Select(c => c.ToRow()), r => r.Id, ct);
        await db.SaveChangesAsync(ct);

        await AddMissingAsync(db.ServiceTypes, MockSeedData.CreateServiceTypes().Select(s => s.ToRow()), r => r.Id, ct);
        await AddMissingAsync(db.Technicians, MockSeedData.CreateTechnicians().Select(t => t.ToRow()), r => r.Id, ct);
        await AddMissingAsync(db.ServiceBays, MockSeedData.CreateServiceBays().Select(b => b.ToRow()), r => r.Id, ct);
        await AddMissingAsync(db.Vehicles, MockSeedData.CreateVehicles().Select(v => v.ToRow()), r => r.Id, ct);
        await db.SaveChangesAsync(ct);

        await transaction.CommitAsync(ct);
    }

    private static async Task AddMissingAsync<TRow>(
        DbSet<TRow> set,
        IEnumerable<TRow> seed,
        Expression<Func<TRow, Guid>> id,
        CancellationToken ct)
        where TRow : class
    {
        var present = (await set.AsNoTracking().Select(id).ToListAsync(ct)).ToHashSet();
        var getId = id.Compile();
        set.AddRange(seed.Where(row => !present.Contains(getId(row))));
    }
}
