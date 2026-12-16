extern alias simulator;

using System.Collections.Concurrent;
using System.Security.Cryptography;
using DisputePortal.Notifications.Persistence;
using DisputePortal.Notifications.Sending;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using simulator::DisputePortal.BankSimulator.Messaging;
using SimulatorProgram = simulator::Program;

namespace DisputePortal.Notifications.Tests;

/// <summary>
/// Sending the outbox to the simulated messaging provider, over real HTTP in memory and a real database: a message is
/// sent once and recorded; a failure waits in the outbox and is sent later; a retry after a lost answer never reaches
/// the client twice; a provider that is down is left alone by the circuit breaker; and a message no longer worth
/// sending is not sent at all.
/// </summary>
public sealed class NotificationSenderTests(NotificationsDatabase database)
{
    private const string ProviderKey = "test-provider-key-0123456789";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_new_message_is_sent_once_and_recorded_with_the_provider_s_id()
    {
        await using var db = await database.CreateMigratedDatabaseAsync();
        await using var provider = new Provider();
        await using var sender = new Sender(db, provider);
        var written = await sender.WriteAsync();

        (await sender.SendDueAsync()).ShouldBe(1);

        var accepted = provider.State.Accepted.ShouldHaveSingleItem();
        accepted.Request.Recipient.ShouldBe(written.CustomerId);
        accepted.Request.Channel.ShouldBe(written.Channel);
        accepted.Request.Body.ShouldBe(written.Body);
        var sent = await sender.ReadAsync(written.Id);
        sent.Status.ShouldBe(NotificationStatus.Sent);
        sent.ProviderMessageId.ShouldBe(accepted.MessageId);
        sent.SentAt.ShouldNotBeNull();
        (await sender.SendDueAsync()).ShouldBe(0);
        provider.State.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task A_failure_waits_in_the_outbox_and_the_message_is_sent_when_it_is_due_again()
    {
        await using var db = await database.CreateMigratedDatabaseAsync();
        await using var provider = new Provider(failFirstCalls: 1);
        await using var sender = new Sender(db, provider);
        var written = await sender.WriteAsync();

        await sender.SendDueAsync();

        var waiting = await sender.ReadAsync(written.Id);
        waiting.Status.ShouldBe(NotificationStatus.Pending);
        waiting.Attempts.ShouldBe(1);
        waiting.LastError.ShouldBe("HTTP 503");
        (waiting.NextAttemptAt - DateTimeOffset.UtcNow).ShouldBeInRange(TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(37));

        // Not due yet: nothing is sent early.
        (await sender.SendDueAsync()).ShouldBe(0);
        await sender.MakeDueAsync(written.Id);
        await sender.SendDueAsync();

        (await sender.ReadAsync(written.Id)).Status.ShouldBe(NotificationStatus.Sent);
        provider.State.Accepted.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_retry_after_a_lost_answer_reaches_the_client_only_once()
    {
        await using var db = await database.CreateMigratedDatabaseAsync();

        // The provider accepts the message but answers after the sender has given up on it.
        await using var provider = new Provider(latencyMilliseconds: 2_000);
        await using var sender = new Sender(db, provider, attemptTimeout: TimeSpan.FromMilliseconds(300));
        var written = await sender.WriteAsync();

        await sender.SendDueAsync();
        var timedOut = await sender.ReadAsync(written.Id);
        timedOut.Status.ShouldBe(NotificationStatus.Pending);
        timedOut.LastError.ShouldBe("Timeout");

        provider.Settings.LatencyMilliseconds = 0;
        await sender.MakeDueAsync(written.Id);
        await sender.SendDueAsync();

        provider.State.Calls.ShouldBe(2);
        var accepted = provider.State.Accepted.ShouldHaveSingleItem();
        (await sender.ReadAsync(written.Id)).ProviderMessageId.ShouldBe(accepted.MessageId);
    }

    [Fact]
    public async Task A_message_the_provider_refuses_fails_and_is_never_tried_again()
    {
        await using var db = await database.CreateMigratedDatabaseAsync();
        await using var provider = new Provider();
        await using var sender = new Sender(db, provider);

        // The provider refuses a message without a recipient: another attempt would be refused too.
        var written = await sender.WriteAsync(customerId: Guid.Empty);

        await sender.SendDueAsync();

        var failed = await sender.ReadAsync(written.Id);
        failed.Status.ShouldBe(NotificationStatus.Failed);
        failed.LastError.ShouldBe("HTTP 400");
        await sender.MakeDueAsync(written.Id);
        (await sender.SendDueAsync()).ShouldBe(0);
        provider.State.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task Refused_credentials_keep_the_message_waiting_instead_of_throwing_it_away()
    {
        await using var db = await database.CreateMigratedDatabaseAsync();
        await using var provider = new Provider();
        await using var sender = new Sender(db, provider, apiKey: "a-key-the-provider-does-not-know");
        var written = await sender.WriteAsync();

        await sender.SendDueAsync();

        var waiting = await sender.ReadAsync(written.Id);
        waiting.Status.ShouldBe(NotificationStatus.Pending);
        waiting.LastError.ShouldBe("HTTP 401");
        provider.State.Accepted.ShouldBeEmpty();
        sender.Logs.ShouldContain(line => line.Contains("refused our credentials", StringComparison.Ordinal));
    }

    [Fact]
    public async Task While_the_provider_is_down_the_circuit_opens_and_the_rest_wait_without_calling_it()
    {
        await using var db = await database.CreateMigratedDatabaseAsync();
        await using var provider = new Provider(failureRate: 1);
        await using var sender = new Sender(db, provider, minimumThroughput: 2);
        for (var i = 0; i < 6; i++)
        {
            await sender.WriteAsync();
        }

        (await sender.SendDueAsync()).ShouldBe(6);

        provider.State.Calls.ShouldBe(2);
        var all = await sender.ReadAllAsync();
        all.ShouldAllBe(n => n.Status == NotificationStatus.Pending);
        all.Count(n => n.Attempts == 1 && n.LastError == "HTTP 503").ShouldBe(2);

        // The four not tried keep their attempts: the outage was not their fault.
        all.Count(n => n.Attempts == 0 && n.LastError == "Circuit open").ShouldBe(4);
        all.Where(n => n.Attempts == 0).ShouldAllBe(n => n.NextAttemptAt > DateTimeOffset.UtcNow.AddSeconds(20));
    }

    [Fact]
    public async Task A_message_not_sent_within_a_day_expires_instead_of_going_out_late()
    {
        await using var db = await database.CreateMigratedDatabaseAsync();
        await using var provider = new Provider();
        await using var sender = new Sender(db, provider);
        var written = await sender.WriteAsync(createdAt: DateTimeOffset.UtcNow.AddHours(-25));

        await sender.SendDueAsync();

        (await sender.ReadAsync(written.Id)).Status.ShouldBe(NotificationStatus.Expired);
        provider.State.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task An_older_message_replaced_by_a_newer_one_about_the_same_dispute_is_not_sent()
    {
        await using var db = await database.CreateMigratedDatabaseAsync();
        await using var provider = new Provider();
        await using var sender = new Sender(db, provider);
        var reference = $"DSP-2026-{RandomNumberGenerator.GetInt32(100_000, 1_000_000)}";
        var older = await sender.WriteAsync(reference: reference, createdAt: DateTimeOffset.UtcNow.AddMinutes(-10), body: "We received your dispute.");
        var newer = await sender.WriteAsync(reference: reference, body: "We have made a decision on your dispute.");

        // The other channel is a different message to the client, and still goes.
        var otherChannel = await sender.WriteAsync(reference: reference, channel: "Push", createdAt: DateTimeOffset.UtcNow.AddMinutes(-10));

        await sender.SendDueAsync();

        (await sender.ReadAsync(older.Id)).Status.ShouldBe(NotificationStatus.Superseded);
        (await sender.ReadAsync(newer.Id)).Status.ShouldBe(NotificationStatus.Sent);
        (await sender.ReadAsync(otherChannel.Id)).Status.ShouldBe(NotificationStatus.Sent);
        provider.State.Accepted.ShouldNotContain(a => a.Request.Channel == older.Channel && a.Request.Body == older.Body);
    }

    [Fact]
    public async Task Two_senders_working_together_send_every_message_exactly_once()
    {
        await using var db = await database.CreateMigratedDatabaseAsync();
        await using var provider = new Provider(latencyMilliseconds: 20);
        await using var first = new Sender(db, provider, batchSize: 5);
        await using var second = new Sender(db, provider, batchSize: 5);
        for (var i = 0; i < 30; i++)
        {
            await first.WriteAsync();
        }

        async Task DrainAsync(Sender sender)
        {
            while (await sender.SendDueAsync() > 0)
            {
            }
        }

        await Task.WhenAll(DrainAsync(first), DrainAsync(second));

        (await first.ReadAllAsync()).ShouldAllBe(n => n.Status == NotificationStatus.Sent);
        provider.State.Calls.ShouldBe(30);
        provider.State.Accepted.Count.ShouldBe(30);
    }

    [Fact]
    public async Task The_wait_between_attempts_doubles_up_to_a_cap_and_respects_the_provider_s_own()
    {
        await using var db = await database.CreateMigratedDatabaseAsync();
        await using var provider = new Provider();
        await using var sender = new Sender(db, provider);

        sender.RetryDelay(1, null).ShouldBeInRange(TimeSpan.FromSeconds(24), TimeSpan.FromSeconds(36));
        sender.RetryDelay(2, null).ShouldBeInRange(TimeSpan.FromSeconds(48), TimeSpan.FromSeconds(72));
        sender.RetryDelay(30, null).ShouldBeInRange(TimeSpan.FromMinutes(24), TimeSpan.FromMinutes(36));
        sender.RetryDelay(1, TimeSpan.FromMinutes(5)).ShouldBe(TimeSpan.FromMinutes(5));
    }

    [Fact]
    public async Task Logs_never_carry_what_a_message_says_or_who_it_is_for()
    {
        await using var db = await database.CreateMigratedDatabaseAsync();
        await using var provider = new Provider(failFirstCalls: 1);
        await using var sender = new Sender(db, provider);
        var written = await sender.WriteAsync(body: "Private words only the client should see.");

        await sender.SendDueAsync();
        await sender.MakeDueAsync(written.Id);
        await sender.SendDueAsync();

        (await sender.ReadAsync(written.Id)).Status.ShouldBe(NotificationStatus.Sent);
        sender.Logs.ShouldNotBeEmpty();
        sender.Logs.ShouldAllBe(line => !line.Contains(written.Body, StringComparison.Ordinal)
            && !line.Contains(written.CustomerId.ToString(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The simulated messaging provider, in memory.</summary>
    private sealed class Provider(int failFirstCalls = 0, double failureRate = 0, int latencyMilliseconds = 0)
        : WebApplicationFactory<SimulatorProgram>
    {
        public SimulatedMessagingProvider State => Services.GetRequiredService<SimulatedMessagingProvider>();

        /// <summary>The provider's live settings: a test changes them between passes, as an operator would switch a fault off.</summary>
        public MessagingProviderOptions Settings => Services.GetRequiredService<IOptionsMonitor<MessagingProviderOptions>>().CurrentValue;

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("Messaging:ApiKey", ProviderKey);
            builder.UseSetting("Messaging:FailFirstCalls", failFirstCalls.ToString(System.Globalization.CultureInfo.InvariantCulture));
            builder.UseSetting("Messaging:FailureRate", failureRate.ToString(System.Globalization.CultureInfo.InvariantCulture));
            builder.UseSetting("Messaging:LatencyMilliseconds", latencyMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    /// <summary>The sender as the service builds it, against an isolated database and the in-memory provider.</summary>
    private sealed class Sender : IAsyncDisposable
    {
        private readonly ServiceProvider _services;
        private readonly NotificationsDatabase.IsolatedDatabase _database;
        private readonly ConcurrentQueue<string> _logs = new();

        public Sender(
            NotificationsDatabase.IsolatedDatabase database,
            Provider provider,
            TimeSpan? attemptTimeout = null,
            string apiKey = ProviderKey,
            int minimumThroughput = 100,
            int batchSize = 50)
        {
            _database = database;
            var http = provider.CreateClient();
            var options = new SendingOptions
            {
                ProviderAddress = provider.Server.BaseAddress,
                ApiKey = apiKey,
                BatchSize = batchSize,
                AttemptTimeout = attemptTimeout ?? TimeSpan.FromSeconds(5),
                MinimumThroughput = minimumThroughput,
            };
            MessagingProviderClient.Configure(http, options);

            _services = new ServiceCollection()
                .AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(new CapturingLoggerProvider(_logs)))
                .AddMetrics()
                .AddNotificationsPersistence(database.AppConnectionString)
                .AddSingleton(TimeProvider.System)
                .AddSingleton(Options.Create(options))
                .AddSingleton<NotificationsTelemetry>()
                .AddSingleton<SendSignal>()
                .AddSingleton<MessagingProviderResilience>()
                .AddTransient(services => new MessagingProviderClient(http, services.GetRequiredService<MessagingProviderResilience>()))
                .AddSingleton<NotificationSender>()
                .BuildServiceProvider();
        }

        public IReadOnlyCollection<string> Logs => _logs;

        public Task<int> SendDueAsync() => _services.GetRequiredService<NotificationSender>().SendDueAsync(Token);

        public TimeSpan RetryDelay(int attempts, TimeSpan? retryAfter) =>
            _services.GetRequiredService<NotificationSender>().RetryDelay(attempts, retryAfter);

        /// <summary>Writes a message as the event handler does, as the service's own login.</summary>
        public async Task<Notification> WriteAsync(
            Guid? customerId = null, string? reference = null, string channel = "Sms", string body = "We received your dispute.",
            DateTimeOffset? createdAt = null)
        {
            var when = createdAt ?? DateTimeOffset.UtcNow;
            var notification = new Notification
            {
                Id = Guid.CreateVersion7(when),
                MessageId = Guid.CreateVersion7(),
                CustomerId = customerId ?? Guid.CreateVersion7(),
                Reference = reference ?? $"DSP-2026-{RandomNumberGenerator.GetInt32(100_000, 1_000_000)}",
                EventType = "DisputeSubmitted",
                Channel = channel,
                Body = body,
                CreatedAt = when,
                NextAttemptAt = when,
            };
            await using var context = Context();
            context.Notifications.Add(notification);
            await context.SaveChangesAsync(Token);
            return notification;
        }

        public async Task<Notification> ReadAsync(Guid id)
        {
            await using var context = Context();
            return await context.Notifications.AsNoTracking().SingleAsync(n => n.Id == id, Token);
        }

        public async Task<List<Notification>> ReadAllAsync()
        {
            await using var context = Context();
            return await context.Notifications.AsNoTracking().ToListAsync(Token);
        }

        /// <summary>Brings a waiting message's next attempt forward to now, instead of waiting out its back-off.</summary>
        public Task MakeDueAsync(Guid id) =>
            _database.ExecuteAsOwnerAsync($"UPDATE notifications.notifications SET next_attempt_at = now() WHERE id = '{id}'");

        public async ValueTask DisposeAsync() => await _services.DisposeAsync();

        private NotificationsDbContext Context()
        {
            var options = new DbContextOptionsBuilder<NotificationsDbContext>();
            NotificationsPersistence.Configure(options, _database.AppConnectionString);
            return new NotificationsDbContext(options.Options);
        }
    }

    /// <summary>Keeps every log line, with its exception, so a test can check what reached the logs.</summary>
    private sealed class CapturingLoggerProvider(ConcurrentQueue<string> lines) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new Logger(lines);

        public void Dispose()
        {
        }

        private sealed class Logger(ConcurrentQueue<string> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                ArgumentNullException.ThrowIfNull(formatter);
                lines.Enqueue($"{formatter(state, exception)} {exception}");
            }
        }
    }
}
