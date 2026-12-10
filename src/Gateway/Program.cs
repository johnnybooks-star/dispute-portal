// Gateway: the only service exposed to the internet. Routes requests to internal services and hosts the web app.

var builder = WebApplication.CreateBuilder(args);

var app = builder.Build();

await app.RunAsync();
