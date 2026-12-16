using System.Diagnostics;
using System.Security.Cryptography;
using DisputePortal.Contracts.Messaging;
using DisputePortal.Notifications.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DisputePortal.Notifications.Sending;

/// <summary>
/// Wakes the sender when a new message is written, so it goes out at once instead of at the next poll. Several
/// wake-ups before the sender looks count as one.
/// </summary>
internal sealed class SendSignal : IDisposable
{
    private readonly SemaphoreSlim _pending = new(0, 1);

    public void Notify()
    {
        try
        {
            _pending.Release();
        }
        catch (SemaphoreFullException)
        {
            // Already signalled and not yet seen: one wake-up is enough.
        }
    }

    public Task<bool> WaitAsync(TimeSpan timeout, CancellationToken cancellationToken) => _pending.WaitAsync(timeout, cancellationToken);

    public void Dispose() => _pending.Dispose();
}

/// <summary>
/// Sends the outbox: takes messages that are due, hands each to the messaging provider, and records what happened.
/// Several instances can run: each takes its own batch with <c>SKIP LOCKED</c> and holds it on a lease, not on an open
/// transaction, so no database connection waits on the provider.
/// </summary>
/// <remarks>
/// A message is sent only while it is still worth sending: one replaced by a newer message about the same dispute on
/// the same channel is superseded, and one not sent within <see cref="SendingOptions.GiveUpAfter"/> expires. The
/// notification's id is the idempotency key, so a retry after a lost answer never reaches the client twice.
/// </remarks>
internal sealed partial class NotificationSender(
    IServiceScopeFactory scopes,
    SendSignal signal,
    IOptions<SendingOptions> options,
    TimeProvider clock,
    NotificationsTelemetry telemetry,
    ILogger<NotificationSender> logger) : BackgroundService
{
    private readonly SendingOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // A full batch means more may be waiting: go again at once. Otherwise wait for a new message or the poll.
                if (await SendDueAsync(stoppingToken) < _options.BatchSize)
                {
                    await signal.WaitAsync(_options.PollInterval, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable CA1031 // A failed pass (the database restarting, say) must not stop sending for good.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                LogPassFailed(logger, exception);
                await Task.Delay(_options.PollInterval, clock, stoppingToken);
            }
        }
    }

    /// <summary>One pass over the outbox: sends what is due, up to a batch. Returns how many messages it took.</summary>
    public async Task<int> SendDueAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NotificationsDbContext>();
        var provider = scope.ServiceProvider.GetRequiredService<MessagingProviderClient>();

        var now = clock.GetUtcNow();
        var batch = await TakeDueAsync(db, now, cancellationToken);
        foreach (var message in batch)
        {
            using var activity = NotificationsTelemetry.Source.StartActivity("notifications.send", ActivityKind.Client);
            activity?.SetTag("notification.channel", message.Channel);
            var outcome = await DeliverAsync(db, provider, message, cancellationToken);
            activity?.SetTag("notification.outcome", outcome);
            telemetry.Delivered.Add(1, new("outcome", outcome), new("channel", message.Channel));
        }

        telemetry.OldestPendingSince = await db.Notifications
            .Where(n => n.Status == NotificationStatus.Pending)
            .MinAsync(n => (DateTimeOffset?)n.CreatedAt, cancellationToken);
        return batch.Count;
    }

    private async Task<string> DeliverAsync(
        NotificationsDbContext db, MessagingProviderClient provider, DueNotification message, CancellationToken cancellationToken)
    {
        // The clock is read again for each message: a batch can take a while when the provider is slow.
        var now = clock.GetUtcNow();
        if (message.Superseded)
        {
            await SetStatusAsync(db, message.Id, NotificationStatus.Superseded, cancellationToken);
            return NotificationStatus.Superseded;
        }

        if (now - message.CreatedAt > _options.GiveUpAfter)
        {
            await SetStatusAsync(db, message.Id, NotificationStatus.Expired, cancellationToken);
            LogExpired(logger, message.Id, message.Channel, message.Attempts);
            return NotificationStatus.Expired;
        }

        var result = await provider.SendAsync(message.Id, new SendMessageRequest(message.Channel, message.CustomerId, message.Body), cancellationToken);
        now = clock.GetUtcNow();
        switch (result)
        {
            case SendResult.Accepted accepted:
                await Pending(db, message.Id).ExecuteUpdateAsync(set => set
                    .SetProperty(n => n.Status, NotificationStatus.Sent)
                    .SetProperty(n => n.SentAt, now)
                    .SetProperty(n => n.ProviderMessageId, accepted.ProviderMessageId)
                    .SetProperty(n => n.LastError, (string?)null), cancellationToken);
                LogSent(logger, message.Id, message.Channel, message.Attempts + 1);
                return NotificationStatus.Sent;

            case SendResult.Refused refused:
                await Pending(db, message.Id).ExecuteUpdateAsync(set => set
                    .SetProperty(n => n.Status, NotificationStatus.Failed)
                    .SetProperty(n => n.Attempts, message.Attempts + 1)
                    .SetProperty(n => n.LastError, refused.Error), cancellationToken);
                LogRefused(logger, message.Id, message.Channel, refused.Error);
                return NotificationStatus.Failed;

            case SendResult.NotTried notTried:
                // The circuit is open. Not the message's fault, so its attempts don't change.
                await Pending(db, message.Id).ExecuteUpdateAsync(set => set
                    .SetProperty(n => n.NextAttemptAt, now + notTried.RetryAfter)
                    .SetProperty(n => n.LastError, "Circuit open"), cancellationToken);
                return "NotTried";

            case SendResult.TryAgain tryAgain:
                var attempts = message.Attempts + 1;
                var wait = RetryDelay(attempts, tryAgain.RetryAfter);
                await Pending(db, message.Id).ExecuteUpdateAsync(set => set
                    .SetProperty(n => n.Attempts, attempts)
                    .SetProperty(n => n.NextAttemptAt, now + wait)
                    .SetProperty(n => n.LastError, tryAgain.Error), cancellationToken);
                if (tryAgain.Error is "HTTP 401" or "HTTP 403")
                {
                    LogCredentialsRefused(logger, tryAgain.Error);
                }
                else
                {
                    LogRetrying(logger, message.Id, message.Channel, tryAgain.Error, attempts, wait);
                }

                return "Retry";

            default:
                throw new UnreachableException($"Unknown send result {result.GetType().Name}.");
        }
    }

    /// <summary>
    /// The wait before the next attempt: doubling from <see cref="SendingOptions.RetryDelay"/> up to the cap, with a
    /// fifth either way of jitter so a provider coming back is not met by every message at the same moment. A longer
    /// wait the provider asked for is respected.
    /// </summary>
    internal TimeSpan RetryDelay(int attempts, TimeSpan? retryAfter)
    {
        var doubling = _options.RetryDelay * Math.Pow(2, Math.Min(attempts - 1, 20));
        var capped = doubling < _options.MaxRetryDelay ? doubling : _options.MaxRetryDelay;

        // From the system's generator, as the project's rules require; jitter needs no secrecy but this costs nothing.
        var jittered = capped * (RandomNumberGenerator.GetInt32(800, 1201) / 1000.0);
        return retryAfter is { } asked && asked > jittered ? asked : jittered;
    }

    /// <summary>
    /// Takes up to a batch of due messages, oldest first, and leases them so no other sender takes them meanwhile. Each
    /// comes with whether a newer message about the same dispute on the same channel has replaced it. Columns come back
    /// in snake_case: the model's naming convention applies to this result type too.
    /// </summary>
    private async Task<List<DueNotification>> TakeDueAsync(NotificationsDbContext db, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var leasedUntil = now + _options.Lease;
        return await db.Database.SqlQuery<DueNotification>($"""
            UPDATE notifications.notifications AS n
            SET next_attempt_at = {leasedUntil}
            WHERE n.id IN (
                SELECT id FROM notifications.notifications
                WHERE status = 'Pending' AND next_attempt_at <= {now}
                ORDER BY next_attempt_at
                LIMIT {_options.BatchSize}
                FOR UPDATE SKIP LOCKED)
            RETURNING
                n.id, n.customer_id, n.channel, n.body, n.attempts, n.created_at,
                EXISTS (
                    SELECT 1 FROM notifications.notifications AS newer
                    WHERE newer.reference = n.reference AND newer.channel = n.channel
                      AND (newer.created_at, newer.id) > (n.created_at, n.id)
                      AND newer.status IN ('Pending', 'Sent')) AS superseded
            """).ToListAsync(cancellationToken);
    }

    private static IQueryable<Notification> Pending(NotificationsDbContext db, Guid id) =>
        db.Notifications.Where(n => n.Id == id && n.Status == NotificationStatus.Pending);

    private static Task<int> SetStatusAsync(NotificationsDbContext db, Guid id, string status, CancellationToken cancellationToken) =>
        Pending(db, id).ExecuteUpdateAsync(set => set.SetProperty(n => n.Status, status), cancellationToken);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Notification {NotificationId} sent by {Channel} on attempt {Attempt}")]
    private static partial void LogSent(ILogger logger, Guid notificationId, string channel, int attempt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Notification {NotificationId} by {Channel} not sent ({Error}); attempt {Attempts}, trying again in {Wait}")]
    private static partial void LogRetrying(ILogger logger, Guid notificationId, string channel, string error, int attempts, TimeSpan wait);

    [LoggerMessage(Level = LogLevel.Error, Message = "The messaging provider refused notification {NotificationId} by {Channel} ({Error}); it will not be sent")]
    private static partial void LogRefused(ILogger logger, Guid notificationId, string channel, string error);

    [LoggerMessage(Level = LogLevel.Error, Message = "The messaging provider refused our credentials ({Error}); check Sending:ApiKey. Messages wait until it is fixed")]
    private static partial void LogCredentialsRefused(ILogger logger, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Notification {NotificationId} by {Channel} expired unsent after {Attempts} attempt(s)")]
    private static partial void LogExpired(ILogger logger, Guid notificationId, string channel, int attempts);

    [LoggerMessage(Level = LogLevel.Error, Message = "A pass over the notifications outbox failed; trying again shortly")]
    private static partial void LogPassFailed(ILogger logger, Exception exception);
}

/// <summary>A message taken from the outbox to send.</summary>
internal sealed record DueNotification(
    Guid Id, Guid CustomerId, string Channel, string Body, int Attempts, DateTimeOffset CreatedAt, bool Superseded);
