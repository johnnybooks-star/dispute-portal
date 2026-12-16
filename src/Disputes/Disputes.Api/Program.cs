// Disputes API: serves transactions, disputes and their timelines to clients and agents.

using Asp.Versioning;
using DisputePortal.BuildingBlocks.Hosting;
using DisputePortal.Disputes.Api;
using DisputePortal.Disputes.Application;
using DisputePortal.Disputes.Domain;
using DisputePortal.Disputes.Infrastructure.CoreBanking;
using DisputePortal.Disputes.Infrastructure.Evidence;
using DisputePortal.Disputes.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.RateLimiting;

if (await HealthCheckCommand.TryRunAsync(args) is { } exitCode)
{
    return exitCode;
}

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults("disputes-api");
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new UtcMicrosecondTimes()));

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

var migrate = args.Contains("--migrate", StringComparer.Ordinal);
var seedDemo = args.Contains("--seed-demo", StringComparer.Ordinal);

// The key for audit fingerprints is a secret, and every real environment must set it: without the same key, no
// fingerprint written today could be checked later. Local development may run without one, on a throwaway key, and so
// may a migration job that seeds nothing: migrations are SQL and write no audit records, so the job never needs the
// key and is not given it (the Helm chart passes it only to a demo seeding job).
var fingerprintKey = builder.Configuration[AuditFingerprint.ConfigurationKey];
var fingerprint = fingerprintKey is { Length: > 0 }
    ? AuditFingerprint.FromHex(fingerprintKey)
    : builder.Environment.IsDevelopment() || (migrate && !seedDemo)
        ? AuditFingerprint.Ephemeral()
        : throw new InvalidOperationException(
            $"{AuditFingerprint.ConfigurationKey} is not configured. Set it to a secret of 32 bytes or more, as hex.");

// The key the gateway signs identities with. The API refuses unsigned identity headers whenever it is set, and it must
// be set outside development; the migrate job never serves requests, so it doesn't need one.
var signingKeyHex = builder.Configuration[IdentitySignature.ConfigurationKey];
var signingKey = signingKeyHex is { Length: > 0 }
    ? IdentitySignature.KeyFrom(signingKeyHex)
    : builder.Environment.IsDevelopment() || migrate || seedDemo
        ? null
        : throw new InvalidOperationException(
            $"{IdentitySignature.ConfigurationKey} is not configured. Set the key the gateway signs identities with, as hex.");
var previousSigningKey = builder.Configuration[IdentitySignature.PreviousKeyConfigurationKey] is { Length: > 0 } previousHex
    ? IdentitySignature.KeyFrom(previousHex)
    : null;
builder.Services.AddSingleton(new IdentitySigningKey(signingKey, previousSigningKey));

builder.Services.AddDisputesPersistence(disputesDatabase, fingerprint);
builder.Services.AddSingleton(new DisputePolicy(new DisputePolicyOptions()));
builder.Services.AddScoped<ClientDisputes>();
builder.Services.AddScoped<StaffDisputes>();

// Supporting documents, unless this run only migrates. A form is read in memory, never spilled to disk, and may hold
// one document and nothing else of size.
if (!migrate)
{
    builder.Services.AddEvidence(builder.Configuration);
    builder.Services.Configure<FormOptions>(options =>
    {
        options.MemoryBufferThreshold = (int)CustomerEndpoints.MaxUploadBytes;
        options.MultipartBodyLengthLimit = CustomerEndpoints.MaxUploadBytes;
        options.ValueCountLimit = 4;
    });

    // At most this many uploads at once per instance (Evidence:ConcurrentUploads), each holding up to 5 MB twice: the
    // form and the document. Any more are asked to try again in a few seconds rather than queued, so a burst of uploads
    // can't take the instance's memory or keep other requests waiting.
    var concurrentUploads = builder.Configuration.GetValue("Evidence:ConcurrentUploads", 8);
    builder.Services.AddRateLimiter(options =>
    {
        options.AddConcurrencyLimiter(CustomerEndpoints.UploadLimiter, limiter =>
        {
            limiter.PermitLimit = concurrentUploads;
            limiter.QueueLimit = 0;
        });
        options.OnRejected = async (context, cancellationToken) =>
        {
            context.HttpContext.Response.Headers.RetryAfter = "10";
            await TypedResults.Problem(
                title: "We can't take documents right now",
                detail: "A lot of documents are being added at the moment. Please try again in a few seconds.",
                statusCode: StatusCodes.Status503ServiceUnavailable).ExecuteAsync(context.HttpContext);
        };
    });
}

// Staff names for the workbench: any configured in StaffDirectory, plus the demo's fictional staff, whose ids only
// ever appear in demo data.
var staffNames = new Dictionary<Guid, string>(DemoStaff.Names);
foreach (var entry in builder.Configuration.GetSection("StaffDirectory").GetChildren())
{
    if (Guid.TryParse(entry.Key, out var staffId) && !string.IsNullOrWhiteSpace(entry.Value))
    {
        staffNames[staffId] = entry.Value;
    }
}

builder.Services.AddSingleton(new StaffDirectory(staffNames));

// The SLA sweep: unanswered questions and closed appeal windows, once a minute, on one instance at a time.
builder.Services.AddSlaSweeper(builder.Configuration.GetSection(SlaSweeperOptions.Section).Get<SlaSweeperOptions>() ?? new SlaSweeperOptions());
builder.Services.AddExceptionHandler<ExceptionMapping>();

// Core banking is simulated with one fictional client until a real adapter exists. See SimulatedCoreBanking.
// Core banking over gRPC when CoreBanking:Address is set (compose, Kubernetes), otherwise the in-process simulation.
builder.Services.AddCoreBanking(builder.Configuration);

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
// `--seed-demo` adds the fictional demo client's past disputes, once. It runs after migrating, in the same job, and is
// refused unless the environment is Development or DemoData:Enabled is set (the compose stack and the demo image).
if (migrate || seedDemo)
{
    if (migrate)
    {
        await app.Services.MigrateDisputesDatabaseAsync();
    }

    if (seedDemo)
    {
        // Fictional data must never land in a real environment by accident: only development, or a deployment that
        // explicitly says it is a demo, may seed it.
        if (!app.Environment.IsDevelopment() && !app.Configuration.GetValue<bool>("DemoData:Enabled"))
        {
            Console.Error.WriteLine("--seed-demo is only allowed in Development or with DemoData:Enabled=true.");
            return 2;
        }

        await app.Services.SeedDemoHistoryAsync();
    }

    return 0;
}

app.UseServiceDefaults();
if (!migrate)
{
    app.UseRateLimiter();
}

app.MapStatusEndpoints();
app.MapCustomerEndpoints();
app.MapStaffEndpoints();

await app.RunAsync();
return 0;

/// <summary>Entry point, made public so integration tests can host the API in memory.</summary>
public partial class Program;
