using System.Net;
using Keyloop.Scheduler.Api.Tests.Fixtures;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Api;

public sealed class HealthEndpointTests
{
    [Fact]
    public async Task Live_ReturnsHealthyPlainText()
    {
        using var factory = new SchedulerApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health/live");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).ShouldBe("Healthy");
    }

    [Fact]
    public async Task Ready_WithTheInMemoryStore_ReturnsHealthy()
    {
        using var factory = new SchedulerApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health/ready");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).ShouldBe("Healthy");
    }

    [Fact]
    public async Task Ready_WhenADependencyIsDown_Returns503ButLiveStaysUp()
    {
        using var factory = new SchedulerApiFactory
        {
            ConfigureTestServices = services => services.AddHealthChecks().AddCheck(
                "database", () => HealthCheckResult.Unhealthy("cannot connect"), tags: ["ready"]),
        };
        using var client = factory.CreateClient();

        using var ready = await client.GetAsync("/health/ready");
        using var live = await client.GetAsync("/health/live");

        ready.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await ready.Content.ReadAsStringAsync()).ShouldBe("Unhealthy");
        live.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task HealthEndpoints_AreNotUnderTheVersionPrefix()
    {
        using var factory = new SchedulerApiFactory();
        using var client = factory.CreateClient();

        using var versioned = await client.GetAsync("/v1/health/live");

        versioned.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    private static HttpClient NoRedirectClient(SchedulerApiFactory factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    [Theory]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    public async Task HealthEndpoints_OverPlainHttp_AreNotRedirectedToHttps(string path)
    {
        // Orchestrator probes use plain HTTP inside the cluster; a 307 would make them fail.
        using var factory = new SchedulerApiFactory { HttpsPort = 5001 };
        using var client = NoRedirectClient(factory);

        using var response = await client.GetAsync(path);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ApiEndpoints_OverPlainHttp_AreStillRedirectedToHttps()
    {
        // Guards the other side of the exclusion: only /health is exempt.
        using var factory = new SchedulerApiFactory { HttpsPort = 5001 };
        using var client = NoRedirectClient(factory);

        using var response = await client.GetAsync("/v1/dealerships");

        response.StatusCode.ShouldBe(HttpStatusCode.TemporaryRedirect);
        response.Headers.Location!.Scheme.ShouldBe("https");
    }

    [Fact]
    public async Task HealthLookalikePath_IsStillRedirected()
    {
        // "/healthcheck" is not "/health/...": the exclusion must match on a path segment, not a prefix of the text.
        using var factory = new SchedulerApiFactory { HttpsPort = 5001 };
        using var client = NoRedirectClient(factory);

        using var response = await client.GetAsync("/healthcheck");

        response.StatusCode.ShouldBe(HttpStatusCode.TemporaryRedirect);
    }
}
