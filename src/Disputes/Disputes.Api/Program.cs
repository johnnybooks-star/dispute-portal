// Disputes API: serves transactions, disputes and their timelines to clients and agents.

var builder = WebApplication.CreateBuilder(args);

var app = builder.Build();

await app.RunAsync();
