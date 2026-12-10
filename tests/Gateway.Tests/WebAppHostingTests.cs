using System.Net;

namespace DisputePortal.Gateway.Tests;

/// <summary>The gateway serves the React app with the right caching rules and supports client-side routes.</summary>
public sealed class WebAppHostingTests : IClassFixture<GatewayFactory>
{
    private readonly HttpClient _client;

    public WebAppHostingTests(GatewayFactory gateway) => _client = gateway.CreateClient();

    [Fact]
    public async Task Hashed_assets_are_cached_for_a_year()
    {
        var response = await GetAsync(GatewayFactory.HashedAsset);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Headers.CacheControl!.ToString().ShouldBe("public, max-age=31536000, immutable");
    }

    [Fact]
    public async Task Index_page_is_revalidated_on_every_load()
    {
        var response = await GetAsync("/");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Headers.CacheControl!.NoCache.ShouldBeTrue();
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldBe(GatewayFactory.IndexHtml);
    }

    [Fact]
    public async Task Client_side_routes_return_the_web_app()
    {
        var response = await GetAsync("/disputes/DSP-2026-000123");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldBe(GatewayFactory.IndexHtml);
    }

    [Fact]
    public async Task Missing_files_return_404_rather_than_the_web_app()
    {
        var response = await GetAsync("/assets/missing.js");

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    private Task<HttpResponseMessage> GetAsync(string path) =>
        _client.GetAsync(new Uri(path, UriKind.Relative), TestContext.Current.CancellationToken);
}
