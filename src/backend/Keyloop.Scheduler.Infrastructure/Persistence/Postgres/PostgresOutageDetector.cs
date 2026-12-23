using System.Net.Sockets;
using Keyloop.Scheduler.Application.Abstractions;
using Npgsql;

namespace Keyloop.Scheduler.Infrastructure.Persistence.Postgres;

/// <summary>
/// Which failures mean "PostgreSQL cannot be used right now" (review finding P-3): no connection could be had (server down,
/// network, connect timeout, pool exhausted, a statement that hit the command timeout), the server refuses for the moment
/// (<c>53300</c> too many connections, <c>57P01</c>/<c>57P02</c> shutting down, <c>57P03</c> starting up) or the connection
/// failed (class <c>08</c>, except <c>08P01</c>, a protocol violation, which is a bug). Everything else, lost races and
/// wrong SQL included, is not: it must not be hidden behind "try again later".
/// </summary>
public sealed class PostgresOutageDetector : IStoreOutageDetector
{
    public bool IsStoreUnavailable(Exception exception)
    {
        // EF Core wraps what Npgsql throws (InvalidOperationException, DbUpdateException), so look down the whole chain.
        for (var cause = exception; cause is not null; cause = cause.InnerException)
        {
            // PostgresException derives from NpgsqlException: the server answered, so its code decides.
            if (cause is PostgresException answered)
            {
                return IsUnavailable(answered.SqlState);
            }

            if (cause is NpgsqlException { InnerException: SocketException or IOException or TimeoutException })
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsUnavailable(string sqlState) => sqlState switch
    {
        PostgresErrorCodes.TooManyConnections or PostgresErrorCodes.AdminShutdown
            or PostgresErrorCodes.CrashShutdown or PostgresErrorCodes.CannotConnectNow => true,
        PostgresErrorCodes.ProtocolViolation => false,
        _ => sqlState.StartsWith("08", StringComparison.Ordinal),
    };
}
