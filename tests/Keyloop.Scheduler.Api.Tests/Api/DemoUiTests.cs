using System.Net;
using Keyloop.Scheduler.Api.Tests.Fixtures;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Api;

/// <summary>Spec 012: the API serves the built React UI from its web root, without changing the error contract (spec 010).</summary>
public sealed class DemoUiTests : IDisposable
{
    private const string Page = "<!doctype html><title>demo ui under test</title>";
    private const string Script = "console.log('demo ui under test');";

    // A stand-in for the Vite output, so the tests do not depend on "npm run build" having run.
    private readonly string _webRoot = Directory.CreateTempSubdirectory("keyloop-ui-").FullName;

    public DemoUiTests()
    {
        File.WriteAllText(Path.Combine(_webRoot, "index.html"), Page);
        Directory.CreateDirectory(Path.Combine(_webRoot, "assets"));
        File.WriteAllText(Path.Combine(_webRoot, "assets", "app.js"), Script);
    }

    public void Dispose() => Directory.Delete(_webRoot, recursive: true);

    [Fact]
    public async Task GetRoot_Development_ServesThePage()
    {
        using var factory = new SchedulerApiFactory { Environment = "Development", WebRoot = _webRoot };

        var response = await factory.CreateClient().GetAsync("/");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("text/html");
        (await response.Content.ReadAsStringAsync()).ShouldBe(Page);
    }

    [Fact]
    public async Task GetAsset_Development_ServesTheFile()
    {
        using var factory = new SchedulerApiFactory { Environment = "Development", WebRoot = _webRoot };

        var response = await factory.CreateClient().GetAsync("/assets/app.js");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).ShouldBe(Script);
    }

    [Fact]
    public async Task GetRoot_ProductionWithDemoUiOn_ServesThePage()
    {
        using var factory = new SchedulerApiFactory { Environment = "Production", WebRoot = _webRoot, DemoUi = true };

        var response = await factory.CreateClient().GetAsync("/");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("Production", null)] // off unless asked for
    [InlineData("Development", false)]
    public async Task GetRoot_DemoUiOff_ReturnsTheNormalNotFoundProblem(string environment, bool? demoUi)
    {
        using var factory = new SchedulerApiFactory { Environment = environment, WebRoot = _webRoot, DemoUi = demoUi };

        var response = await factory.CreateClient().GetAsync("/");

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
    }

    [Theory]
    [InlineData("/no-such-page")]
    [InlineData("/v1/no-such-route")]
    public async Task GetUnknownRoute_DemoUiOn_StaysANotFoundProblem(string path)
    {
        using var factory = new SchedulerApiFactory { Environment = "Development", WebRoot = _webRoot };

        var response = await factory.CreateClient().GetAsync(path);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
    }
}
