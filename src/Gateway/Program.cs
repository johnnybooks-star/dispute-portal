// Gateway: the only service exposed to the internet. Routes /api requests to the internal services, adds security
// headers to every response and hosts the web app.

using DisputePortal.BuildingBlocks.Hosting;
using DisputePortal.Gateway;

if (await HealthCheckCommand.TryRunAsync(args) is { } exitCode)
{
    return exitCode;
}

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults("gateway");
builder.AddValkey();
builder.AddSignIn();
builder.AddSecurityHeaders();
builder.AddTraceContextBoundary();
builder.Services.AddReverseProxy()
    .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"))
    .RemoveUntrustedRequestHeaders()
    .AddCustomerIdentity(builder.Configuration, requireSigningKey: !builder.Environment.IsDevelopment());
builder.Services.AddTrustedProxies(builder.Configuration);
builder.Services.AddClientRateLimits(builder.Configuration);

var app = builder.Build();

app.UseServiceDefaults();
if (TrustedProxies.AnyConfigured(app.Configuration))
{
    app.UseForwardedHeaders();
}
app.UseSignIn();
app.UseRateLimiter();
app.UseWebAppStaticFiles();

app.MapSignInEndpoints(app.Configuration);
app.MapReverseProxy().ConfigureEndpoints(DocumentUploads.AllowLargerBodies);
app.MapWebAppFallback();

await app.RunAsync();
return 0;

/// <summary>Entry point, made public so integration tests can host the gateway in memory.</summary>
public partial class Program;
