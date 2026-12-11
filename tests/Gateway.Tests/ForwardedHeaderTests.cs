using System.Net.Http.Json;

namespace DisputePortal.Gateway.Tests;

/// <summary>
/// Headers that tell a server who the caller is, which host or scheme was used, or which method or path to run
/// instead, are only trustworthy when a proxy we control wrote them. The gateway is that proxy, so it never forwards
/// a caller's version of them.
/// </summary>
public sealed class ForwardedHeaderTests
{
    private const string CallerValue = "203.0.113.66";

    [Theory]
    [InlineData("X-Real-IP")]
    [InlineData("X-Original-For")]
    [InlineData("X-Original-Host")]
    [InlineData("X-Original-Proto")]
    [InlineData("X-Original-Prefix")]
    [InlineData("X-Client-IP")]
    [InlineData("True-Client-IP")]
    [InlineData("CF-Connecting-IP")]
    [InlineData("Fastly-Client-IP")]
    [InlineData("X-Cluster-Client-IP")]
    [InlineData("Forwarded")]
    [InlineData("X-Forwarded-Server")]
    [InlineData("X-Forwarded-Port")]
    [InlineData("X-Forwarded-Scheme")]
    [InlineData("X-Host")]
    [InlineData("X-Original-URL")]
    [InlineData("X-Rewrite-URL")]
    [InlineData("X-HTTP-Method-Override")]
    [InlineData("X-HTTP-Method")]
    [InlineData("X-Method-Override")]
    public async Task A_header_only_a_trusted_proxy_may_write_is_not_forwarded(string header)
    {
        var received = await SendThroughGatewayAsync(header, CallerValue);

        received.ShouldNotContainKey(header.ToLowerInvariant());
    }

    [Theory]
    [InlineData("X-Forwarded-For")]
    [InlineData("X-Forwarded-Host")]
    [InlineData("X-Forwarded-Proto")]
    [InlineData("X-Forwarded-Prefix")]
    public async Task Standard_forwarding_headers_are_replaced_with_what_the_gateway_saw(string header)
    {
        var received = await SendThroughGatewayAsync(header, CallerValue);

        received.GetValueOrDefault(header.ToLowerInvariant(), string.Empty).ShouldNotContain(CallerValue);
    }

    [Fact]
    public async Task Headers_the_api_needs_still_arrive()
    {
        await using var api = await FakeApi.StartAsync();
        await using var gateway = new GatewayFactory { ApiAddress = api.Address };

        using var request = new HttpRequestMessage(HttpMethod.Get, FakeApi.HeadersPath);
        request.Headers.TryAddWithoutValidation("If-Match", "\"3\"");
        request.Headers.TryAddWithoutValidation("Accept-Language", "en-ZA");
        request.Headers.TryAddWithoutValidation("Idempotency-Key", "0193f1a2-5a1e-7000-8000-000000000001");
        var response = await gateway.CreateClient().SendAsync(request, TestContext.Current.CancellationToken);
        var received = await response.Content.ReadFromJsonAsync<Dictionary<string, string>>(TestContext.Current.CancellationToken);

        received!["if-match"].ShouldBe("\"3\"");
        received["accept-language"].ShouldBe("en-ZA");
        received["idempotency-key"].ShouldBe("0193f1a2-5a1e-7000-8000-000000000001");
    }

    private static async Task<Dictionary<string, string>> SendThroughGatewayAsync(string header, string value)
    {
        await using var api = await FakeApi.StartAsync();
        await using var gateway = new GatewayFactory { ApiAddress = api.Address };

        using var request = new HttpRequestMessage(HttpMethod.Get, FakeApi.HeadersPath);
        request.Headers.TryAddWithoutValidation(header, header == "Forwarded" ? $"for={value}" : value);
        var response = await gateway.CreateClient().SendAsync(request, TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Dictionary<string, string>>(TestContext.Current.CancellationToken))!;
    }
}
