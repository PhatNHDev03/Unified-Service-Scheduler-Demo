using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Api;

/// <summary>
/// Review finding H-5: the ordinary ways of starting the API keep their bookings. Read from the files themselves, because no
/// test starts the application through a launch profile.
/// </summary>
public sealed class LaunchProfileTests
{
    private static string RepositoryFile(params string[] path)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Keyloop.Scheduler.sln")))
        {
            directory = directory.Parent;
        }

        directory.ShouldNotBeNull("the tests run from inside the repository");
        return File.ReadAllText(Path.Combine([directory.FullName, .. path]));
    }

    private static Dictionary<string, string?> ConnectionStringsByProfile()
    {
        using var settings = JsonDocument.Parse(
            RepositoryFile("src", "backend", "Keyloop.Scheduler.Api", "Properties", "launchSettings.json"));
        return settings.RootElement.GetProperty("profiles").EnumerateObject().ToDictionary(
            profile => profile.Name,
            profile => profile.Value.GetProperty("environmentVariables").TryGetProperty("ConnectionStrings__Scheduler", out var value)
                ? value.GetString()
                : null);
    }

    // The value of "NAME: value" in the postgres service of docker-compose.yml.
    private static string Compose(string name) =>
        Regex.Match(RepositoryFile("docker-compose.yml"), $@"^\s+{name}:\s*(\S+)\s*$", RegexOptions.Multiline).Groups[1].Value;

    [Fact]
    public void TheFirstProfile_WhichDotnetRunPicks_UsesPostgres()
    {
        ConnectionStringsByProfile().Keys.First().ShouldBe("http");
    }

    [Theory]
    [InlineData("http")]
    [InlineData("https")]
    public void DefaultProfiles_ConnectToTheDatabaseComposeStarts(string profile)
    {
        var connectionString = ConnectionStringsByProfile()[profile];

        connectionString.ShouldNotBeNullOrWhiteSpace();
        var target = new NpgsqlConnectionStringBuilder(connectionString);
        // Compose publishes on 127.0.0.1 only. "localhost" also means ::1, and on Windows each refused attempt there costs
        // about two seconds before Npgsql tries the next address.
        target.Host.ShouldBe("127.0.0.1");
        var published = Regex.Match(RepositoryFile("docker-compose.yml"), @"""127\.0\.0\.1:\$\{KEYLOOP_PG_PORT:-(\d+)\}:5432""");
        published.Success.ShouldBeTrue("compose publishes PostgreSQL on the loopback address");
        target.Port.ShouldBe(int.Parse(published.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
        target.Database.ShouldBe(Compose("POSTGRES_DB"));
        target.Username.ShouldBe(Compose("POSTGRES_USER"));
        target.Password.ShouldBe(Compose("POSTGRES_PASSWORD"));
    }

    [Fact]
    public void TheInMemoryProfile_OverridesAnyConnectionStringWithAnEmptyOne()
    {
        ConnectionStringsByProfile()["http-inmemory"].ShouldBe(string.Empty);
    }
}
