using System.Net.Sockets;
using Keyloop.Scheduler.Infrastructure.Persistence.Postgres;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Infrastructure;

/// <summary>Which failures become <c>503</c> (spec 010). Everything not listed there must stay a <c>500</c>.</summary>
public sealed class PostgresOutageDetectorTests
{
    private static readonly PostgresOutageDetector Detector = new();

    private static PostgresException Server(string sqlState) => new("scripted", "ERROR", "ERROR", sqlState);

    [Theory]
    [InlineData("53300")] // too_many_connections
    [InlineData("57P01")] // admin_shutdown
    [InlineData("57P02")] // crash_shutdown
    [InlineData("57P03")] // cannot_connect_now
    [InlineData("08000")] // connection_exception
    [InlineData("08001")]
    [InlineData("08006")] // connection_failure
    public void IsStoreUnavailable_AServerThatCannotTakeTheRequest_IsTrue(string sqlState)
    {
        Detector.IsStoreUnavailable(Server(sqlState)).ShouldBeTrue();
        // As EF Core hands it over: wrapped.
        Detector.IsStoreUnavailable(new InvalidOperationException("wrapper", new DbUpdateException("save", Server(sqlState)))).ShouldBeTrue();
    }

    [Theory]
    [InlineData("08P01")] // protocol_violation: a bug
    [InlineData("23505")]
    [InlineData("23P01")]
    [InlineData("23503")]
    [InlineData("40001")]
    [InlineData("40P01")]
    [InlineData("55P03")]
    [InlineData("42P01")] // undefined_table
    [InlineData("28P01")] // invalid_password: a configuration mistake, not a passing outage
    [InlineData("53100")] // disk_full
    [InlineData("57014")] // query_canceled
    [InlineData("P0001")]
    [InlineData("XX000")]
    public void IsStoreUnavailable_AnyOtherAnswerOfTheServer_IsFalse(string sqlState)
    {
        Detector.IsStoreUnavailable(new InvalidOperationException("wrapper", Server(sqlState))).ShouldBeFalse();
    }

    [Theory]
    [InlineData(typeof(SocketException))]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(TimeoutException))]
    public void IsStoreUnavailable_NpgsqlCouldNotTalkToTheServer_IsTrue(Type cause)
    {
        var error = new NpgsqlException("scripted", (Exception)Activator.CreateInstance(cause)!);

        Detector.IsStoreUnavailable(new InvalidOperationException("wrapper", error)).ShouldBeTrue();
    }

    /// <summary>
    /// Review finding R-1: the real failure, not a scripted one. <c>.invalid</c> is reserved (RFC 6761) and never resolves,
    /// which is what a stopped database service looks like inside a Compose network.
    /// </summary>
    [Fact]
    public async Task IsStoreUnavailable_TheHostNameDoesNotResolve_IsTrue()
    {
        await using var connection = new NpgsqlConnection("Host=no-such-host.invalid;Username=u;Password=p;Timeout=5");

        var error = await Should.ThrowAsync<Exception>(() => connection.OpenAsync());

        Detector.IsStoreUnavailable(error).ShouldBeTrue($"{error.GetType().Name}: {error.Message}");
        Detector.IsStoreUnavailable(new InvalidOperationException("wrapper", error)).ShouldBeTrue();
    }

    [Fact]
    public void IsStoreUnavailable_ErrorsThatAreNotAboutReachingTheDatabase_AreFalse()
    {
        Detector.IsStoreUnavailable(new NpgsqlException("misuse of the driver")).ShouldBeFalse();
        Detector.IsStoreUnavailable(new NpgsqlException("bad value", new InvalidCastException())).ShouldBeFalse();
        Detector.IsStoreUnavailable(new TimeoutException("something else timed out")).ShouldBeFalse();
        Detector.IsStoreUnavailable(new IOException("a file")).ShouldBeFalse();
        Detector.IsStoreUnavailable(new InvalidOperationException("a bug")).ShouldBeFalse();
    }
}
