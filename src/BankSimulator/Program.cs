// Bank simulator: stands in for core banking over gRPC, with fictional data only and faults that can be switched on
// to test the portal's resilience (ChaosOptions). The portal's API calls it through the same adapter it would use
// against the bank's real core banking system.

using DisputePortal.BankSimulator;
using DisputePortal.BuildingBlocks.Hosting;
using DisputePortal.Disputes.Infrastructure.CoreBanking;
using Microsoft.AspNetCore.Server.Kestrel.Core;

if (await HealthCheckCommand.TryRunAsync(args) is { } exitCode)
{
    return exitCode;
}

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults("bank-simulator");

// gRPC needs HTTP/2. Without TLS there is no negotiation, so the service port speaks HTTP/2 only; the management port
// stays HTTP/1 for health checks.
var managementPort = ServiceDefaults.ManagementPort(builder.Configuration);
builder.WebHost.ConfigureKestrel(kestrel => kestrel.ConfigureEndpointDefaults(listen =>
    listen.Protocols = listen.IPEndPoint?.Port == managementPort ? HttpProtocols.Http1 : HttpProtocols.Http2));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<SimulatedCoreBanking>();
builder.Services.AddSingleton<ChaosState>();
builder.Services.AddOptions<ChaosOptions>().BindConfiguration(ChaosOptions.Section).ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddGrpc(options => options.EnableDetailedErrors = false);

var app = builder.Build();
app.UseServiceDefaults();
app.MapGrpcService<CoreBankingService>();

await app.RunAsync();
return 0;

/// <summary>Entry point, made public so integration tests can host the simulator in memory.</summary>
public partial class Program;
