using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace DisputePortal.BuildingBlocks.Hosting;

/// <summary>
/// OpenTelemetry traces, metrics and logs for a service. Trace context is propagated on every outgoing HTTP call, so
/// one trace follows a request across the gateway and every service it reaches.
/// </summary>
internal static class Telemetry
{
    /// <summary>
    /// Bucket edges, in seconds, for request durations. The defaults have no edge at 300 ms, so the read objective
    /// ("answered within 300 ms", docs/slo.md) could only be estimated; every objective's threshold is an edge here.
    /// </summary>
    private static readonly double[] RequestDurationBuckets = [0.005, 0.01, 0.025, 0.05, 0.1, 0.2, 0.3, 0.5, 0.75, 1, 2.5, 5, 10];

    public static void AddTelemetry(this IHostApplicationBuilder builder, string serviceName)
    {
        builder.Logging.AddOpenTelemetry(logging =>
        {
            logging.IncludeFormattedMessage = true;
            logging.IncludeScopes = true;
        });

        var openTelemetry = builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(serviceName, serviceVersion: AppVersion.Current))
            .WithTracing(tracing => tracing
                // Health probes run every few seconds and would drown out real traffic in the traces.
                .AddAspNetCoreInstrumentation(options =>
                    options.Filter = context => !context.Request.Path.StartsWithSegments("/health"))
                .AddHttpClientInstrumentation()
                .AddSource("Yarp.ReverseProxy"))
            .WithMetrics(metrics => metrics
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation()
                .AddView("http.server.request.duration", new ExplicitBucketHistogramConfiguration { Boundaries = RequestDurationBuckets }));

        // Export only when a collector is configured, so local runs and tests work without one.
        // OTEL_EXPORTER_OTLP_ENDPOINT is the standard OpenTelemetry setting, e.g. http://lgtm:4317 in docker compose.
        if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
        {
            openTelemetry.UseOtlpExporter();
        }
    }
}
