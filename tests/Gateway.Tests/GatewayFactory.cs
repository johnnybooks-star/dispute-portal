using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace DisputePortal.Gateway.Tests;

/// <summary>
/// Hosts the gateway in memory in the Production environment, with a temporary web root that mimics the Vite build
/// output and the API route pointed at <see cref="ApiAddress"/>.
/// </summary>
public sealed class GatewayFactory : WebApplicationFactory<Program>
{
    public const string IndexHtml = "<!doctype html><title>Dispute Portal</title>";
    public const string HashedAsset = "/assets/index-3f2a9c1.js";

    private readonly string _webRoot = CreateWebRoot();

    /// <summary>Where /api requests are forwarded. Defaults to a closed port, so nothing answers.</summary>
    public string ApiAddress { get; init; } = "http://127.0.0.1:1/";

    /// <summary>The demo client the gateway signs everyone in as. Null means no identity is configured.</summary>
    public string? DemoCustomerId { get; init; }

    /// <summary>The key the gateway signs identities with, as the API would share it. Tests may override it in Settings.</summary>
    public const string SigningKeyHex = "5f5f5f5f5f5f5f5f5f5f5f5f5f5f5f5f5f5f5f5f5f5f5f5f5f5f5f5f5f5f5f5f";

    /// <summary>Extra settings for one test, such as a lower rate limit.</summary>
    public Dictionary<string, string> Settings { get; init; } = [];

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production");
        builder.UseSetting(WebHostDefaults.WebRootKey, _webRoot);
        builder.UseSetting("ReverseProxy:Clusters:api:Destinations:primary:Address", ApiAddress);
        builder.UseSetting(DisputePortal.BuildingBlocks.Hosting.IdentitySignature.ConfigurationKey, SigningKeyHex);
        if (DemoCustomerId is not null)
        {
            builder.UseSetting("DemoIdentity:CustomerId", DemoCustomerId);
        }

        foreach (var (key, value) in Settings)
        {
            builder.UseSetting(key, value);
        }
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && Directory.Exists(_webRoot))
        {
            Directory.Delete(_webRoot, recursive: true);
        }
    }

    private static string CreateWebRoot()
    {
        var root = Directory.CreateTempSubdirectory("gateway-wwwroot-").FullName;
        Directory.CreateDirectory(Path.Combine(root, "assets"));
        File.WriteAllText(Path.Combine(root, "index.html"), IndexHtml);
        File.WriteAllText(Path.Combine(root, HashedAsset.TrimStart('/')), "console.log('app')");
        return root;
    }
}
