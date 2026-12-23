using Keyloop.Scheduler.Application.Abstractions;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Keyloop.Scheduler.Api.Extensions;

/// <summary>Spec 006: <c>/health/live</c> (process only) and <c>/health/ready</c> (dependencies), unversioned.</summary>
public static class HealthExtensions
{
    public const string ReadyTag = "ready";

    public static IServiceCollection AddSchedulerHealth(this IServiceCollection services, bool usesDatabase)
    {
        var checks = services.AddHealthChecks();

        // The in-memory store has nothing that can be down; the check keeps /health/ready meaningful and extensible.
        checks.AddCheck("store", () => HealthCheckResult.Healthy("in-memory or configured store is registered"), tags: [ReadyTag]);

        if (usesDatabase)
        {
            checks.AddCheck<DatabaseReadyHealthCheck>("database", tags: [ReadyTag]);
        }

        return services;
    }

    public static WebApplication MapSchedulerHealth(this WebApplication app)
    {
        // No dependency checks for liveness: a database outage must not make the orchestrator restart the process.
        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
        app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = registration => registration.Tags.Contains(ReadyTag) });
        return app;
    }
}

/// <summary>
/// Ready only when the database answers a real round trip within <see cref="Timeout"/>, so a stuck or paused database gives 503
/// instead of a hung probe. The Api knows only <see cref="IDatabaseProbe"/>; how to ask PostgreSQL lives in Infrastructure.
/// </summary>
public sealed class DatabaseReadyHealthCheck : IHealthCheck
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    private readonly IDatabaseProbe _probe;

    public DatabaseReadyHealthCheck(IDatabaseProbe probe)
    {
        _probe = probe;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);

        try
        {
            // WaitAsync as well as the token: a probe that ignores its token still cannot hold the readiness request longer than Timeout.
            await _probe.PingAsync(timeout.Token).WaitAsync(Timeout, cancellationToken);
            return HealthCheckResult.Healthy();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy("The database did not answer a SELECT 1 in time.", ex);
        }
    }
}
