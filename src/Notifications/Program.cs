// Notifications: reads dispute events from Kafka, writes the client's messages to its outbox, and sends them to the
// messaging provider (SMS and push). Runs separately from the disputes service, so a slow provider can never delay a
// dispute. Its only endpoints are health checks.

using DisputePortal.BuildingBlocks.Hosting;
using DisputePortal.Notifications;
using DisputePortal.Notifications.Kafka;
using DisputePortal.Notifications.Messages;
using DisputePortal.Notifications.Persistence;
using DisputePortal.Notifications.Sending;
using Microsoft.Extensions.Options;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

if (await HealthCheckCommand.TryRunAsync(args) is { } exitCode)
{
    return exitCode;
}

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults("notifications");

// Connects as a login in notifications_app, which can only record what it handled and sent, in its own schema.
var database = builder.Configuration.GetConnectionString("Notifications")
    ?? throw new InvalidOperationException("ConnectionStrings:Notifications is required.");
builder.Services.AddNotificationsPersistence(database);
builder.Services.AddHealthChecks()
    .AddNpgSql(database, name: "postgres", tags: [ServiceDefaults.ReadyTag], timeout: TimeSpan.FromSeconds(2));

// `--migrate` applies this service's migrations and exits: a one-off job before a release, run as the schema owner.
if (args.Contains("--migrate", StringComparer.Ordinal))
{
    using var migrator = builder.Build();
    await migrator.Services.MigrateNotificationsDatabaseAsync();
    return 0;
}

builder.Services.AddOptions<ConsumerOptions>()
    .BindConfiguration(ConsumerOptions.Section)
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<NotificationsTelemetry>();
builder.Services.AddScoped<DisputeEventHandler>();
builder.Services.AddSingleton<DeadLetterPublisher>();
builder.Services.AddHostedService<DisputeEventConsumer>();

// Sending: the provider's address and key are checked before anything is consumed, like Kafka's settings.
builder.Services.AddOptions<SendingOptions>()
    .BindConfiguration(SendingOptions.Section)
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddSingleton<SendSignal>();
builder.Services.AddSingleton<MessagingProviderResilience>();
builder.Services.AddHttpClient<MessagingProviderClient>((services, http) =>
    MessagingProviderClient.Configure(http, services.GetRequiredService<IOptions<SendingOptions>>().Value));
builder.Services.AddSingleton<NotificationSender>();
builder.Services.AddHostedService(services => services.GetRequiredService<NotificationSender>());

builder.Services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddSource(NotificationsTelemetry.Name));
builder.Services.ConfigureOpenTelemetryMeterProvider(metrics => metrics.AddMeter(NotificationsTelemetry.Name));

var app = builder.Build();
app.UseServiceDefaults();

await app.RunAsync();
return 0;

/// <summary>Entry point, made public so integration tests can host the service in memory.</summary>
public partial class Program;
