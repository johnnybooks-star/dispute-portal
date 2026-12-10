// Worker: runs background jobs that must not slow down client requests.

var builder = Host.CreateApplicationBuilder(args);

using var host = builder.Build();

await host.RunAsync();
