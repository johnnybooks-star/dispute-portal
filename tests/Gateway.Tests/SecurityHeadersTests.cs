using System.Net;

namespace DisputePortal.Gateway.Tests;

/// <summary>Every response from the gateway carries the browser security headers and rejects unknown host names.</summary>
public sealed class SecurityHeadersTests : IClassFixture<GatewayFactory>
{
    private readonly HttpClient _client;

    public SecurityHeadersTests(GatewayFactory gateway) => _client = gateway.CreateClient();

    [Theory]
    [InlineData("/")]
    [InlineData("/health/live")]
    [InlineData(GatewayFactory.HashedAsset)]
    [InlineData("/assets/missing.js")]
    public async Task Security_headers_are_on_every_response(string path)
    {
        var response = await _client.GetAsync(new Uri(path, UriKind.Relative), TestContext.Current.CancellationToken);

        var csp = Header(response, "Content-Security-Policy");
        csp.ShouldContain("default-src 'self'");
        csp.ShouldContain("script-src 'self'");
        csp.ShouldContain("frame-ancestors 'none'");
        csp.ShouldNotContain("unsafe-inline");

        Header(response, "X-Content-Type-Options").ShouldBe("nosniff");
        Header(response, "Referrer-Policy").ShouldBe("no-referrer");
        Header(response, "Permissions-Policy").ShouldBe("camera=(), microphone=(), geolocation=()");
        Header(response, "Cross-Origin-Opener-Policy").ShouldBe("same-origin");
        Header(response, "Strict-Transport-Security").ShouldStartWith("max-age=63072000");
    }

    [Fact]
    public async Task Requests_for_unknown_host_names_are_rejected()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.Host = "evil.example";

        var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    private static string Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) || response.Content.Headers.TryGetValues(name, out values)
            ? string.Join(", ", values)
            : string.Empty;
}
