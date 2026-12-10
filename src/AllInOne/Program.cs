// All-in-one host: runs every module in one process so the demo starts with a single docker run.

var builder = WebApplication.CreateBuilder(args);

var app = builder.Build();

await app.RunAsync();
