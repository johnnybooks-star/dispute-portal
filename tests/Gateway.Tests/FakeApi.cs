using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;

namespace DisputePortal.Gateway.Tests;

/// <summary>
/// A real HTTP server on a random local port that stands in for the Disputes API. It echoes back what the gateway
/// forwarded, so tests can check the path and headers that arrived, and it can send back hostile response headers.
/// </summary>
public sealed class FakeApi : IAsyncDisposable
{
    public const string EchoPath = "/api/v1/status";
    public const string HostileHeadersPath = "/api/v1/hostile-headers";
    public const string HeadersPath = "/api/v1/headers";
    public const string StaffHeadersPath = "/api/v1/staff/headers";
    public const string CacheablePath = "/api/v1/cacheable";

    private readonly WebApplication _app;

    private FakeApi(WebApplication app, string address)
    {
        _app = app;
        Address = address;
    }

    /// <summary>Base address of the running server, for example http://127.0.0.1:49152/.</summary>
    public string Address { get; }

    public static async Task<FakeApi> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");

        // The test output folder contains the gateway's appsettings.json, which only allows the host name "localhost".
        // The gateway calls this server by IP address, so accept any host name here.
        builder.Configuration["AllowedHosts"] = "*";

        var app = builder.Build();

        app.MapGet(EchoPath, (HttpRequest request) => Results.Ok(new EchoResponse(
            request.Path.Value ?? string.Empty,
            request.Headers.TraceParent.ToString(),
            request.Headers.TraceState.ToString(),
            request.Headers.Baggage.ToString(),
            request.Headers["X-Real-IP"].ToString(),
            request.Headers["X-Customer-Id"].ToString())));

        app.MapPost(EchoPath, () => Results.Ok());

        // Stands in for the document upload: reads the whole body and says how much arrived.
        app.MapPost("/api/v1/disputes/{disputeId:guid}/evidence", async (HttpRequest request) =>
        {
            using var copy = new MemoryStream();
            await request.Body.CopyToAsync(copy);
            return Results.Ok(new { received = copy.Length });
        });

        // Every request header that arrived, with names in lower case, so tests can check what was not forwarded.
        app.MapGet(HeadersPath, (HttpRequest request) => Results.Ok(
            request.Headers.ToDictionary(header => header.Key.ToLowerInvariant(), header => header.Value.ToString())));
        app.MapGet(StaffHeadersPath, (HttpRequest request) => Results.Ok(
            request.Headers.ToDictionary(header => header.Key.ToLowerInvariant(), header => header.Value.ToString())));

        // Simulates a misconfigured internal service that sends headers the gateway must override or remove.
        app.MapGet(HostileHeadersPath, (HttpResponse response) =>
        {
            response.Headers.ContentSecurityPolicy = "default-src *";
            response.Headers.Server = "hostile-server/1.0";
            response.Headers["X-Powered-By"] = "hostile-framework";
            return Results.Ok();
        });

        // Simulates a service that marks a response with personal data as cacheable by browsers and shared caches.
        app.MapGet(CacheablePath, (HttpResponse response) =>
        {
            response.Headers.CacheControl = "public, max-age=86400";
            response.Headers.Expires = "Thu, 31 Dec 2099 00:00:00 GMT";
            return Results.Ok();
        });

        await app.StartAsync();

        var address = app.Services.GetRequiredService<IServer>().Features.GetRequiredFeature<IServerAddressesFeature>()
            .Addresses.Single();

        return new FakeApi(app, address.TrimEnd('/') + "/");
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    /// <summary>What the fake API received from the gateway.</summary>
    public sealed record EchoResponse(string Path, string TraceParent, string TraceState, string Baggage, string RealIp, string CustomerId);
}
