// Disputes API: serves transactions, disputes and their timelines to clients and agents.

using Asp.Versioning;
using DisputePortal.BuildingBlocks.Hosting;
using DisputePortal.Disputes.Api;
using DisputePortal.Disputes.Application;
using DisputePortal.Disputes.Domain;
using DisputePortal.Disputes.Infrastructure.CoreBanking;
using DisputePortal.Disputes.Infrastructure.Persistence;

if (await HealthCheckCommand.TryRunAsync(args) is { } exitCode)
{
    return exitCode;
}

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults("disputes-api");
builder.Services.AddSingleton(TimeProvider.System);

// The version is part of the URL (/api/v1/...), so clients can see which contract they call and move between versions
// on their own schedule.
builder.Services.AddApiVersioning(options =>
{
    options.DefaultApiVersion = new ApiVersion(1);
    options.ReportApiVersions = true;
    options.ApiVersionReader = new UrlSegmentApiVersionReader();
});

var disputesDatabase = builder.Configuration.GetConnectionString("Disputes")
    ?? throw new InvalidOperationException("Connection string 'Disputes' is not configured.");

builder.Services.AddDisputesPersistence(disputesDatabase);
builder.Services.AddSingleton(new DisputePolicy(new DisputePolicyOptions()));
builder.Services.AddScoped<ClientDisputes>();
builder.Services.AddExceptionHandler<ExceptionMapping>();

// Core banking is simulated with one fictional client until a real adapter exists. See SimulatedCoreBanking.
builder.Services.AddSingleton<ICoreBanking, SimulatedCoreBanking>();

// Readiness checks only PostgreSQL, the system of record: without it the API cannot do anything useful.
// Kafka and Valkey are deliberately excluded. Events wait in the outbox while Kafka is down and the cache falls back to
// the source, so taking every API instance out of service for those outages would cause the outage we designed around.
// See docs/adr/0016-health-probes.md.
builder.Services.AddHealthChecks()
    .AddNpgSql(disputesDatabase, name: "postgres", tags: [ServiceDefaults.ReadyTag], timeout: TimeSpan.FromSeconds(2));

var app = builder.Build();

// `--migrate` applies database migrations and exits. It runs as a one-off job before a release, connected as the
// schema owner, so the running API can use a role that is not allowed to change the schema.
//
// `--seed-demo` adds the fictional demo client's past disputes, once. It runs after migrating, in the same job, in the
// demo and local environments only.
var migrate = args.Contains("--migrate", StringComparer.Ordinal);
var seedDemo = args.Contains("--seed-demo", StringComparer.Ordinal);
if (migrate || seedDemo)
{
    if (migrate)
    {
        await app.Services.MigrateDisputesDatabaseAsync();
    }

    if (seedDemo)
    {
        await app.Services.SeedDemoHistoryAsync();
    }

    return 0;
}

app.UseServiceDefaults();
app.MapStatusEndpoints();
app.MapCustomerEndpoints();

await app.RunAsync();
return 0;

/// <summary>Entry point, made public so integration tests can host the API in memory.</summary>
public partial class Program;
