using System.Net;
using System.Net.Http.Json;

namespace DisputePortal.Gateway.Tests;

/// <summary>The gateway forwards /api requests to the API and carries the caller's trace through.</summary>
public sealed class RoutingTests
{
    [Fact]
    public async Task Api_requests_are_forwarded_to_the_api_service()
    {
        await using var api = await FakeApi.StartAsync();
        await using var gateway = new GatewayFactory { ApiAddress = api.Address };

        var response = await gateway.CreateClient().GetAsync(new Uri("/api/v1/status", UriKind.Relative), TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var echo = await response.Content.ReadFromJsonAsync<FakeApi.EchoResponse>(TestContext.Current.CancellationToken);
        echo!.Path.ShouldBe("/api/v1/status");
    }

    [Fact]
    public async Task Trace_context_is_propagated_to_the_api()
    {
        // W3C trace context: version-traceid-parentid-flags. The gateway must keep the trace id and add its own span.
        const string traceId = "4bf92f3577b34da6a3ce929d0e0e4736";
        await using var api = await FakeApi.StartAsync();
        await using var gateway = new GatewayFactory { ApiAddress = api.Address };

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/status");
        request.Headers.Add("traceparent", $"00-{traceId}-00f067aa0ba902b7-01");
        var response = await gateway.CreateClient().SendAsync(request, TestContext.Current.CancellationToken);

        var echo = await response.Content.ReadFromJsonAsync<FakeApi.EchoResponse>(TestContext.Current.CancellationToken);
        echo!.TraceParent.ShouldStartWith($"00-{traceId}-");
        echo.TraceParent.ShouldNotContain("00f067aa0ba902b7", customMessage: "the gateway should add its own span");
    }

    [Fact]
    public async Task Api_unavailable_returns_502_without_exposing_details()
    {
        await using var gateway = new GatewayFactory();

        var response = await gateway.CreateClient().GetAsync(new Uri("/api/v1/status", UriKind.Relative), TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadGateway);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        body.ShouldNotContain("127.0.0.1");
        body.ShouldNotContain("Exception");
    }
}
