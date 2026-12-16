// Bank simulator: stands in for the bank's systems the portal calls, with fictional data only and faults that can be
// switched on to test the portal's resilience. Core banking over gRPC (ChaosOptions), called by the API through the
// same adapter it would use against the real system; and the messaging gateway over HTTP (MessagingProviderOptions),
// called by the notifications service.

using DisputePortal.BankSimulator;
using DisputePortal.BankSimulator.Messaging;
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
// and the messaging provider's port stay HTTP/1.
var managementPort = ServiceDefaults.ManagementPort(builder.Configuration);
var messagingPort = builder.Configuration.GetValue($"{MessagingProviderOptions.Section}:Port", new MessagingProviderOptions().Port);
builder.WebHost.ConfigureKestrel(kestrel => kestrel.ConfigureEndpointDefaults(listen =>
    listen.Protocols = listen.IPEndPoint?.Port == managementPort || listen.IPEndPoint?.Port == messagingPort
        ? HttpProtocols.Http1
        : HttpProtocols.Http2));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<SimulatedCoreBanking>();
builder.Services.AddSingleton<ChaosState>();
builder.Services.AddOptions<ChaosOptions>().BindConfiguration(ChaosOptions.Section).ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddGrpc(options => options.EnableDetailedErrors = false);
builder.Services.AddSingleton<SimulatedMessagingProvider>();
builder.Services.AddOptions<MessagingProviderOptions>()
    .BindConfiguration(MessagingProviderOptions.Section).ValidateDataAnnotations().ValidateOnStart();

var app = builder.Build();
app.UseServiceDefaults();
app.MapGrpcService<CoreBankingService>();
SimulatedMessagingProvider.Map(app);

await app.RunAsync();
return 0;

/// <summary>Entry point, made public so integration tests can host the simulator in memory.</summary>
public partial class Program;
