// Worker: background processing that must not slow down client requests. Today it runs the outbox relay, which
// publishes dispute events to Kafka in order (ADR-0005). It serves no API: its only endpoints are health checks.

using DisputePortal.BuildingBlocks.Hosting;
using DisputePortal.Worker.Kafka;
using DisputePortal.Worker.Outbox;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

if (await HealthCheckCommand.TryRunAsync(args) is { } exitCode)
{
    return exitCode;
}

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults("worker");

// The relay connects as a login in disputes_relay, which can read the outbox and record delivery, and nothing else.
var outboxDatabase = builder.Configuration.GetConnectionString("Outbox")
    ?? throw new InvalidOperationException("ConnectionStrings:Outbox is required.");

builder.Services.AddHealthChecks()
    .AddNpgSql(outboxDatabase, name: "postgres", tags: [ServiceDefaults.ReadyTag], timeout: TimeSpan.FromSeconds(2));

builder.Services.AddOptions<OutboxRelayOptions>()
    .BindConfiguration(OutboxRelayOptions.Section)
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddOptions<KafkaOptions>()
    .BindConfiguration(KafkaOptions.Section)
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<OutboxTelemetry>();
builder.Services.AddSingleton(_ => new OutboxStore(outboxDatabase));
builder.Services.AddSingleton<IMessagePublisher, KafkaPublisher>();
builder.Services.AddHostedService<OutboxRelay>();

builder.Services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddSource(OutboxTelemetry.Name));
builder.Services.ConfigureOpenTelemetryMeterProvider(metrics => metrics.AddMeter(OutboxTelemetry.Name));

var app = builder.Build();
app.UseServiceDefaults();

await app.RunAsync();
return 0;

/// <summary>Entry point, made public so integration tests can host the worker in memory.</summary>
public partial class Program;
