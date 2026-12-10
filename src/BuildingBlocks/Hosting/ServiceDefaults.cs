using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace DisputePortal.BuildingBlocks.Hosting;

/// <summary>
/// Standard setup shared by every web service: telemetry, health endpoints, RFC 9457 problem details for errors and
/// hardened server defaults. Each service calls <see cref="AddServiceDefaults"/> and <see cref="UseServiceDefaults"/>.
/// </summary>
public static class ServiceDefaults
{
    /// <summary>
    /// Tag for checks that only prove the process is responsive. Liveness must never check other systems: if it did,
    /// a short database outage would make Kubernetes restart every instance at once and turn a blip into an outage.
    /// </summary>
    public const string LiveTag = "live";

    /// <summary>
    /// Tag for checks on dependencies the service cannot work without. A failing readiness check takes the instance
    /// out of load balancing without restarting it.
    /// </summary>
    public const string ReadyTag = "ready";

    public static WebApplicationBuilder AddServiceDefaults(this WebApplicationBuilder builder, string serviceName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);

        // Do not advertise the web server in responses.
        builder.WebHost.ConfigureKestrel(options => options.AddServerHeader = false);

        builder.AddTelemetry(serviceName);

        // Errors are returned as application/problem+json with the trace id, so a client can quote it to support and
        // the request can be found in the traces. Stack traces are never included.
        builder.Services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
            context.ProblemDetails.Extensions["traceId"] =
                Activity.Current?.TraceId.ToString() ?? context.HttpContext.TraceIdentifier);

        builder.Services.AddHealthChecks()
            .AddCheck("self", () => HealthCheckResult.Healthy(), [LiveTag]);

        return builder;
    }

    public static WebApplication UseServiceDefaults(this WebApplication app)
    {
        app.UseExceptionHandler();
        app.UseStatusCodePages();

        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = check => check.Tags.Contains(LiveTag) });
        app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains(ReadyTag) });

        // A separate start-up endpoint lets a slow-starting instance be given extra time without loosening the
        // liveness probe. It reports the liveness checks until a service has start-up work of its own to wait for.
        app.MapHealthChecks("/health/startup", new HealthCheckOptions { Predicate = check => check.Tags.Contains(LiveTag) });

        return app;
    }
}
