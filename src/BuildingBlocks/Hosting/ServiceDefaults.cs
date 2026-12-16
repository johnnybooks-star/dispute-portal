using System.Diagnostics;
using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Configuration;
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

    /// <summary>
    /// The largest request body any service accepts. The largest legitimate body is a dispute with a 2,000-character
    /// description, a few kilobytes, so 64 KiB leaves room without letting a caller make a service hold tens of
    /// megabytes in memory (Kestrel's default is about 30 MB).
    /// </summary>
    public const long MaxRequestBodyBytes = 64 * 1024;

    public static WebApplicationBuilder AddServiceDefaults(this WebApplicationBuilder builder, string serviceName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);

        // Do not advertise the web server in responses.
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;

            // Enforced while the body streams in, so a body without a declared length is cut off too.
            options.Limits.MaxRequestBodySize = MaxRequestBodyBytes;
        });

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

    /// <summary>
    /// Optional setting naming a separate port for health endpoints. When set, health answers only there and that port
    /// answers nothing else, so the public port never exposes health and the management port never exposes the app.
    /// </summary>
    public const string ManagementPortSetting = "Management:Port";

    public static WebApplication UseServiceDefaults(this WebApplication app)
    {
        app.UseExceptionHandler();
        app.UseStatusCodePages();

        // A body that declares itself too large is refused before any of it is read, with problem details rather
        // than Kestrel's bare 413. Kestrel's limit above catches a body that lies about its length or declares none.
        // The few endpoints that take a file say so with LargeRequestBody, and only they get a larger limit.
        app.Use((context, next) =>
        {
            var large = context.GetEndpoint()?.Metadata.GetMetadata<LargeRequestBody>();
            if (large is not null && context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
            {
                size.MaxRequestBodySize = large.MaxBytes;
            }

            return context.Request.ContentLength > (large?.MaxBytes ?? MaxRequestBodyBytes)
                ? Results.Problem(
                        title: "That request is too large",
                        detail: large?.TooLargeDetail ?? "Please shorten what you've written and try again.",
                        statusCode: StatusCodes.Status413PayloadTooLarge)
                    .ExecuteAsync(context)
                : next(context);
        });

        if (ManagementPort(app.Configuration) is { } managementPort)
        {
            // Judged by the port the connection arrived on. RequireHost("*:port") would judge by the Host header,
            // which the caller writes, so a request to the public port could simply claim the management port.
            app.Use((context, next) =>
            {
                var isHealth = context.Request.Path.StartsWithSegments("/health");
                var onManagementPort = context.Connection.LocalPort == managementPort;
                if (isHealth != onManagementPort)
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return Task.CompletedTask;
                }

                return next(context);
            });
        }

        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = check => check.Tags.Contains(LiveTag) });
        app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains(ReadyTag) });

        // A separate start-up endpoint lets a slow-starting instance be given extra time without loosening the
        // liveness probe. It reports the liveness checks until a service has start-up work of its own to wait for.
        app.MapHealthChecks("/health/startup", new HealthCheckOptions { Predicate = check => check.Tags.Contains(LiveTag) });

        return app;
    }

    /// <summary>Reads <see cref="ManagementPortSetting"/>, refusing to start on a value that is not a usable port.</summary>
    public static int? ManagementPort(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var value = configuration[ManagementPortSetting];
        if (value is null)
        {
            return null;
        }

        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
        {
            throw new InvalidOperationException($"{ManagementPortSetting} must be a port number from 1 to 65535.");
        }

        return port;
    }
}

/// <summary>
/// Endpoint metadata: this endpoint takes a body larger than <see cref="ServiceDefaults.MaxRequestBodyBytes"/>, up to
/// <paramref name="MaxBytes"/>, because it carries a file. Every other endpoint keeps the small limit.
/// </summary>
/// <param name="MaxBytes">The largest body accepted, enforced while it streams in.</param>
/// <param name="TooLargeDetail">What a client is told when the body is larger.</param>
public sealed record LargeRequestBody(long MaxBytes, string TooLargeDetail);
