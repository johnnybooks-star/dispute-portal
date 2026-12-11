using System.Net;

namespace DisputePortal.Gateway.Tests;

/// <summary>
/// The cookie policy (docs/legal/cookie-policy.md) says the portal sets no cookies until sign-in is added. Every kind of
/// response the gateway produces is checked: the web app, its assets, client-side routes, and API errors.
/// </summary>
public sealed class CookieTests(GatewayFactory gateway) : IClassFixture<GatewayFactory>
{
    private readonly HttpClient _client = gateway.CreateClient();

    [Theory]
    [InlineData("/")]
    [InlineData(GatewayFactory.HashedAsset)]
    [InlineData("/disputes/DSP-2026-000123")]
    [InlineData("/api/v1/status")]
    [InlineData("/health/live")]
    public async Task No_response_sets_a_cookie(string path)
    {
        using var response = await _client.GetAsync(new Uri(path, UriKind.Relative), TestContext.Current.CancellationToken);

        response.StatusCode.ShouldNotBe(HttpStatusCode.NotFound);
        response.Headers.Contains("Set-Cookie").ShouldBeFalse();
    }
}
