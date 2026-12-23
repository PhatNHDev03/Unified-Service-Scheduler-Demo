using Keyloop.Scheduler.Application.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Keyloop.Scheduler.Infrastructure.Persistence.Postgres;

/// <summary>
/// <c>SELECT 1</c>. Opening a connection is not proof enough (a pooled connection can be dead, and a paused server still accepts
/// the TCP connection), so the probe waits for an actual answer from PostgreSQL.
/// </summary>
public sealed class PostgresDatabaseProbe : IDatabaseProbe
{
    private readonly IDbContextFactory<SchedulerDbContext> _factory;

    public PostgresDatabaseProbe(IDbContextFactory<SchedulerDbContext> factory)
    {
        _factory = factory;
    }

    public async Task PingAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var answer = await db.Database.SqlQuery<int>($"SELECT 1 AS \"Value\"").SingleAsync(ct);
        if (answer != 1)
        {
            throw new InvalidOperationException($"SELECT 1 returned {answer}.");
        }
    }
}
