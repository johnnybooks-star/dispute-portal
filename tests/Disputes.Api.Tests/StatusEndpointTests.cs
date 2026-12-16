using System.Net;
using System.Text.Json;

namespace DisputePortal.Disputes.Api.Tests;

/// <summary>The versioned status endpoint, and RFC 9457 problem details for requests that cannot be served.</summary>
public sealed class StatusEndpointTests(ApiFactory api) : IClassFixture<ApiFactory>
{
    private readonly HttpClient _client = api.CreateClient();

    [Fact]
    public async Task Status_reports_the_service_but_never_the_build_it_runs()
    {
        var response = await GetAsync("/api/v1/status");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var body = await ReadJsonAsync(response);
        body.RootElement.GetProperty("service").GetString().ShouldBe("disputes-api");
        // Anyone can call it, so it must not say which commit is deployed: that helps match a deployment to known
        // flaws. Operators read the version from the image labels and the telemetry instead.
        body.RootElement.TryGetProperty("version", out _).ShouldBeFalse();
        body.RootElement.GetRawText().ShouldNotContain(DisputePortal.BuildingBlocks.Hosting.AppVersion.Abbreviated);
        response.Headers.GetValues("api-supported-versions").ShouldContain("1.0");
    }

    // The version is part of the path, so a version that does not exist is a resource that does not exist.
    [Fact]
    public async Task Unsupported_api_version_returns_404_problem_details()
    {
        var response = await GetAsync("/api/v2/status");

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
    }

    [Fact]
    public async Task Unknown_routes_return_problem_details_with_a_trace_id()
    {
        var response = await GetAsync("/api/v1/does-not-exist");

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        using var body = await ReadJsonAsync(response);
        body.RootElement.GetProperty("traceId").GetString().ShouldNotBeNullOrWhiteSpace();
    }

    private Task<HttpResponseMessage> GetAsync(string path) =>
        _client.GetAsync(new Uri(path, UriKind.Relative), TestContext.Current.CancellationToken);

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response) =>
        await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken),
            cancellationToken: TestContext.Current.CancellationToken);
}
