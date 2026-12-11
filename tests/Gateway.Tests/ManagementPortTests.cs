using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace DisputePortal.Gateway.Tests;

/// <summary>
/// With <c>Management:Port</c> set, health endpoints answer only on that port and the port answers nothing else. The
/// check uses the port the connection arrived on, so these tests run the gateway on real Kestrel: the in-memory test
/// server has no ports, and a Host header is chosen by the caller and proves nothing.
/// </summary>
public sealed class ManagementPortTests
{
    [Fact]
    public async Task Health_answers_on_the_management_port()
    {
        await using var gateway = await KestrelGateway.StartAsync();

        var response = await gateway.Management.GetAsync(new Uri("/health/live", UriKind.Relative), TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    [InlineData("/health/startup")]
    public async Task Health_is_not_found_on_the_public_port(string path)
    {
        await using var gateway = await KestrelGateway.StartAsync();

        var response = await gateway.Public.GetAsync(new Uri(path, UriKind.Relative), TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_host_header_naming_the_management_port_does_not_reach_health()
    {
        await using var gateway = await KestrelGateway.StartAsync();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.Host = $"localhost:{gateway.ManagementPort}";
        var response = await gateway.Public.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_management_port_serves_nothing_but_health()
    {
        await using var gateway = await KestrelGateway.StartAsync();

        var app = await gateway.Management.GetAsync(new Uri("/", UriKind.Relative), TestContext.Current.CancellationToken);
        var api = await gateway.Management.GetAsync(new Uri(FakeApi.EchoPath, UriKind.Relative), TestContext.Current.CancellationToken);

        app.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        api.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_public_port_still_serves_the_web_app()
    {
        await using var gateway = await KestrelGateway.StartAsync();

        var response = await gateway.Public.GetAsync(new Uri("/", UriKind.Relative), TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldBe(GatewayFactory.IndexHtml);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("65536")]
    [InlineData("eighty")]
    public void An_invalid_management_port_stops_the_gateway_starting(string port)
    {
        using var gateway = new GatewayFactory { Settings = { ["Management:Port"] = port } };

        Should.Throw<Exception>(() => gateway.CreateClient());
    }

    /// <summary>The gateway on two free local ports, the second one configured as the management port.</summary>
    private sealed class KestrelGateway : IAsyncDisposable
    {
        private readonly GatewayFactory _gateway;
        private readonly WebApplicationFactory<Program> _factory;

        private KestrelGateway(GatewayFactory gateway, WebApplicationFactory<Program> factory, int publicPort, int managementPort)
        {
            _gateway = gateway;
            _factory = factory;
            ManagementPort = managementPort;
            Public = new HttpClient { BaseAddress = new Uri($"http://localhost:{publicPort}") };
            Management = new HttpClient { BaseAddress = new Uri($"http://localhost:{managementPort}") };
        }

        public int ManagementPort { get; }

        public HttpClient Public { get; }

        public HttpClient Management { get; }

        public static Task<KestrelGateway> StartAsync()
        {
            var publicPort = FreePort();
            var managementPort = FreePort();
            var gateway = new GatewayFactory { Settings = { ["Management:Port"] = managementPort.ToString(CultureInfo.InvariantCulture) } };
            var factory = gateway.WithWebHostBuilder(builder => builder.UseUrls($"http://127.0.0.1:{publicPort}", $"http://127.0.0.1:{managementPort}"));
            factory.UseKestrel();
            factory.StartServer();
            return Task.FromResult(new KestrelGateway(gateway, factory, publicPort, managementPort));
        }

        public async ValueTask DisposeAsync()
        {
            Public.Dispose();
            Management.Dispose();
            await _factory.DisposeAsync();
            await _gateway.DisposeAsync();
        }

        // The operating system picks a free port; it is released straight away for Kestrel to take.
        private static int FreePort()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
    }
}
