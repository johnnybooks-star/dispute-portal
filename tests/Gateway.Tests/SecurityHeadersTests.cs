using System.Net;

namespace DisputePortal.Gateway.Tests;

/// <summary>
/// Every response the gateway produces carries the browser security headers, including proxied responses, and requests
/// for unknown host names are rejected.
/// </summary>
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
    public async Task Proxied_responses_cannot_weaken_or_remove_the_security_headers()
    {
        await using var api = await FakeApi.StartAsync();
        await using var gateway = new GatewayFactory { ApiAddress = api.Address };

        var response = await gateway.CreateClient().GetAsync(
            new Uri(FakeApi.HostileHeadersPath, UriKind.Relative), TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        Header(response, "Content-Security-Policy").ShouldStartWith("default-src 'self'");
        Header(response, "Server").ShouldBeEmpty();
        Header(response, "X-Powered-By").ShouldBeEmpty();
    }

    [Fact]
    public async Task Api_responses_are_not_cached_unless_the_service_allows_it()
    {
        await using var api = await FakeApi.StartAsync();
        await using var gateway = new GatewayFactory { ApiAddress = api.Address };

        var response = await gateway.CreateClient().GetAsync(
            new Uri(FakeApi.EchoPath, UriKind.Relative), TestContext.Current.CancellationToken);

        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
    }

    [Fact]
    public async Task Requests_for_unknown_host_names_are_rejected()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.Host = "evil.example";

        var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_rejected_host_name_gets_the_security_headers_and_no_page()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Host = "evil.example";

        var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        Header(response, "Content-Security-Policy").ShouldContain("default-src 'self'");
        Header(response, "X-Content-Type-Options").ShouldBe("nosniff");
        Header(response, "Strict-Transport-Security").ShouldNotBeEmpty();
        Header(response, "Server").ShouldBeEmpty();
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldBeEmpty();
    }

    [Fact]
    public async Task An_api_response_is_never_stored_even_if_the_service_says_it_may_be()
    {
        await using var api = await FakeApi.StartAsync();
        await using var gateway = new GatewayFactory { ApiAddress = api.Address };

        var response = await gateway.CreateClient().GetAsync(
            new Uri(FakeApi.CacheablePath, UriKind.Relative), TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        Header(response, "Cache-Control").ShouldBe("no-store");
        Header(response, "Expires").ShouldBeEmpty();
    }

    private static string Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) || response.Content.Headers.TryGetValues(name, out values)
            ? string.Join(", ", values)
            : string.Empty;
}
