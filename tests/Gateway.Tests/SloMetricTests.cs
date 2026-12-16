using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Metrics;

namespace DisputePortal.Gateway.Tests;

/// <summary>
/// The service level objectives are measured from the request duration histogram (docs/slo.md), so its buckets must
/// have an edge at each objective's threshold. Without one, "answered within 300 ms" could only be estimated.
/// </summary>
public sealed class SloMetricTests
{
    [Fact]
    public async Task The_request_duration_histogram_has_a_bucket_edge_at_every_objective_threshold()
    {
        var exported = new List<Metric>();
        await using var api = await FakeApi.StartAsync();
        await using var baseGateway = new GatewayFactory { ApiAddress = api.Address };
        await using var gateway = baseGateway.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureOpenTelemetryMeterProvider(metrics => metrics.AddInMemoryExporter(exported))));

        (await gateway.CreateClient().GetAsync(new Uri(FakeApi.EchoPath, UriKind.Relative), TestContext.Current.CancellationToken))
            .EnsureSuccessStatusCode();
        gateway.Services.GetRequiredService<MeterProvider>().ForceFlush();

        var duration = exported.First(m => m.Name == "http.server.request.duration");
        var edges = new List<double>();
        foreach (ref readonly var point in duration.GetMetricPoints())
        {
            foreach (var bucket in point.GetHistogramBuckets())
            {
                edges.Add(bucket.ExplicitBound);
            }

            break;
        }

        edges.ShouldContain(0.3);
        edges.ShouldContain(0.5);
        edges.ShouldContain(1.0);
    }
}
