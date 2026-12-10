using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Trace;

namespace DisputePortal.Gateway.Tests;

/// <summary>
/// The gateway forwards /api requests to the API, starts a new trace for every request and passes that trace on, and
/// never forwards trace context or forwarding headers chosen by the caller.
/// </summary>
public sealed class RoutingTests
{
    private const string CallerTraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    [Fact]
    public async Task Api_requests_are_forwarded_to_the_api_service()
    {
        await using var api = await FakeApi.StartAsync();
        await using var gateway = new GatewayFactory { ApiAddress = api.Address };

        var response = await gateway.CreateClient().GetAsync(new Uri(FakeApi.EchoPath, UriKind.Relative), TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var echo = await response.Content.ReadFromJsonAsync<FakeApi.EchoResponse>(TestContext.Current.CancellationToken);
        echo!.Path.ShouldBe(FakeApi.EchoPath);
    }

    [Fact]
    public async Task Trace_context_and_forwarding_headers_from_the_caller_are_not_trusted()
    {
        await using var api = await FakeApi.StartAsync();
        await using var gateway = new GatewayFactory { ApiAddress = api.Address };

        using var request = new HttpRequestMessage(HttpMethod.Get, FakeApi.EchoPath);
        request.Headers.Add("traceparent", $"00-{CallerTraceId}-00f067aa0ba902b7-01");
        request.Headers.Add("tracestate", "vendor=injected");
        request.Headers.Add("baggage", "role=admin,userId=victim");
        request.Headers.Add("X-Real-IP", "203.0.113.66");
        var response = await gateway.CreateClient().SendAsync(request, TestContext.Current.CancellationToken);

        var echo = await response.Content.ReadFromJsonAsync<FakeApi.EchoResponse>(TestContext.Current.CancellationToken);
        echo!.TraceParent.ShouldNotBeNullOrEmpty("the gateway must still pass its own trace on");
        echo.TraceParent.ShouldNotContain(CallerTraceId);
        echo.TraceState.ShouldBeEmpty();
        echo.Baggage.ShouldBeEmpty();
        echo.RealIp.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_gateway_trace_continues_in_the_api()
    {
        var exported = new List<Activity>();
        await using var api = await FakeApi.StartAsync();
        await using var baseGateway = new GatewayFactory { ApiAddress = api.Address };
        await using var gateway = baseGateway.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddInMemoryExporter(exported))));

        var response = await gateway.CreateClient().GetAsync(new Uri(FakeApi.EchoPath, UriKind.Relative), TestContext.Current.CancellationToken);
        var echo = await response.Content.ReadFromJsonAsync<FakeApi.EchoResponse>(TestContext.Current.CancellationToken);

        // traceparent is version-traceid-spanid-flags. The gateway must have exported its own server span in that trace.
        var traceIdReceivedByApi = echo!.TraceParent.Split('-')[1];
        await WaitForServerSpanAsync(exported, traceIdReceivedByApi);
    }

    [Fact]
    public async Task Api_unavailable_returns_502_problem_details_without_internal_details()
    {
        await using var gateway = new GatewayFactory();

        var response = await gateway.CreateClient().GetAsync(new Uri(FakeApi.EchoPath, UriKind.Relative), TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadGateway);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        body.ShouldNotContain("127.0.0.1");
        body.ShouldNotContain("Exception");
    }

    // The gateway's server span is exported when the request finishes, which can be a moment after the client has read
    // the response. The exporter also sees spans from gateways in other tests running in parallel, so the span is found
    // by its trace id rather than by position.
    private static async Task WaitForServerSpanAsync(List<Activity> exported, string traceId)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            lock (exported)
            {
                if (exported.Any(activity => activity.Kind == ActivityKind.Server && activity.TraceId.ToHexString() == traceId))
                {
                    return;
                }
            }

            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        throw new ShouldAssertException($"The gateway did not export a server span for trace {traceId}.");
    }
}
