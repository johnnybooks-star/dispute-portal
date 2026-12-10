using System.Net;

namespace DisputePortal.Disputes.Api.Tests;

/// <summary>
/// Liveness and readiness answer different questions. Liveness asks "is the process stuck?" and must not depend on
/// other systems. Readiness asks "can this instance serve requests?" and fails when the database is unavailable.
/// </summary>
public sealed class HealthEndpointTests(ApiFactory api) : IClassFixture<ApiFactory>
{
    private readonly HttpClient _client = api.CreateClient();

    [Fact]
    public async Task Liveness_stays_healthy_when_the_database_is_down()
    {
        var response = await GetAsync("/health/live");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Startup_stays_healthy_when_the_database_is_down()
    {
        var response = await GetAsync("/health/startup");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Readiness_fails_when_the_database_is_down()
    {
        var response = await GetAsync("/health/ready");

        response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
    }

    [Fact]
    public async Task Health_responses_are_never_cached()
    {
        var response = await GetAsync("/health/live");

        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
    }

    private Task<HttpResponseMessage> GetAsync(string path) =>
        _client.GetAsync(new Uri(path, UriKind.Relative), TestContext.Current.CancellationToken);
}
