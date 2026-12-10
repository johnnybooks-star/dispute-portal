// Notifications: consumes dispute events and sends client notifications. Runs separately so a slow provider cannot delay disputes.

var builder = Host.CreateApplicationBuilder(args);

using var host = builder.Build();

await host.RunAsync();
