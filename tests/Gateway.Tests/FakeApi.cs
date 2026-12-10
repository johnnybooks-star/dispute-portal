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
/// forwarded, so tests can check the path and the trace context that arrived.
/// </summary>
public sealed class FakeApi : IAsyncDisposable
{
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
        app.MapGet("/api/v1/status", (HttpRequest request) => Results.Ok(new EchoResponse(
            request.Path.Value ?? string.Empty,
            request.Headers.TraceParent.ToString())));

        await app.StartAsync();

        var address = app.Services.GetRequiredService<IServer>().Features.GetRequiredFeature<IServerAddressesFeature>()
            .Addresses.Single();

        return new FakeApi(app, address.TrimEnd('/') + "/");
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    public sealed record EchoResponse(string Path, string TraceParent);
}
