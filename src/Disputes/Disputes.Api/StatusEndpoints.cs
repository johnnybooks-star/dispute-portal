using DisputePortal.BuildingBlocks.Hosting;

namespace DisputePortal.Disputes.Api;

/// <summary>
/// A lightweight endpoint that confirms the API is reachable through the gateway and reports which build is running.
/// </summary>
internal static class StatusEndpoints
{
    public static IEndpointRouteBuilder MapStatusEndpoints(this IEndpointRouteBuilder app)
    {
        var v1 = app.NewVersionedApi("Status")
            .MapGroup("/api/v{version:apiVersion}")
            .HasApiVersion(1.0);

        v1.MapGet("/status", (TimeProvider clock) =>
                TypedResults.Ok(new StatusResponse("disputes-api", clock.GetUtcNow())))
            .WithName("GetStatus")
            .AllowAnonymous();

        return app;
    }
}

/// <summary>Response body for <c>GET /api/v1/status</c>.</summary>
/// <summary>
/// Public, so it says only that the service answers. The version is deliberately left out: it would tell anyone which
/// build is deployed. Operators read it from the image labels and the telemetry resource.
/// </summary>
internal sealed record StatusResponse(string Service, DateTimeOffset Time);
