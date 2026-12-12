using System.Diagnostics;
using Microsoft.Extensions.Options;
using Npgsql;

namespace DisputePortal.Worker.Outbox;

/// <summary>
/// Publishes the outbox to Kafka (ADR-0005). Every instance runs this, but only the one holding the leader lock works;
/// the others wait as standbys and take over within <see cref="OutboxRelayOptions.StandbyDelay"/> if it stops.
/// </summary>
/// <remarks>
/// Each round reads the next messages, at most one per dispute, publishes them together, and records each result.
/// A message is marked sent only after Kafka confirms it, so delivery is at least once: a relay that stops between
/// the two sends it again, and consumers ignore the repeat by its id. A failed message waits with an increasing delay
/// and nothing behind it for the same dispute overtakes it; after the last attempt it is set aside for an operator.
/// </remarks>
internal sealed partial class OutboxRelay(
    OutboxStore store,
    IMessagePublisher publisher,
    OutboxTelemetry telemetry,
    IOptions<OutboxRelayOptions> options,
    TimeProvider clock,
    ILogger<OutboxRelay> logger) : BackgroundService
{
    private static readonly TimeSpan BacklogInterval = TimeSpan.FromSeconds(10);

    private readonly OutboxRelayOptions _options = options.Value;
    private DateTimeOffset _nextCleanup = DateTimeOffset.MinValue;
    private DateTimeOffset _nextBacklog = DateTimeOffset.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var lease = await store.TryLeadAsync(stoppingToken);
                if (lease is null)
                {
                    await Task.Delay(_options.StandbyDelay, clock, stoppingToken);
                    continue;
                }

                LogLeading(logger);
                await LeadAsync(lease, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception) when (exception is NpgsqlException or TimeoutException)
            {
                // The database went away. Whatever was published but not yet recorded goes again once it is back.
                LogDatabaseUnavailable(logger, exception);
                await Task.Delay(_options.ErrorDelay, clock, stoppingToken);
            }
        }
    }

    /// <summary>Works as the active relay until stopped or until the lease's connection fails.</summary>
    private async Task LeadAsync(RelayLease lease, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var sent = await RunOnceAsync(lease, stoppingToken);
            await HousekeepAsync(lease, stoppingToken);
            if (sent == 0)
            {
                await Task.Delay(_options.IdleDelay, clock, stoppingToken);
            }
        }
    }

    /// <summary>
    /// One round: reads the messages that are due, publishes them, and records each result. Returns how many were
    /// published. Messages in one round belong to different disputes, so publishing them together keeps each
    /// dispute's order.
    /// </summary>
    public async Task<int> RunOnceAsync(RelayLease lease, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lease);

        var batch = await lease.NextBatchAsync(_options.BatchSize, clock.GetUtcNow(), cancellationToken);
        if (batch.Count == 0)
        {
            return 0;
        }

        var results = await Task.WhenAll(batch.Select(message => PublishAsync(message, cancellationToken)));

        var now = clock.GetUtcNow();
        var published = results.Where(r => r.Error is null).Select(r => r.Message.Id).ToList();
        await lease.MarkPublishedAsync(published, now, cancellationToken);
        telemetry.Published.Add(published.Count);

        foreach (var (message, error) in results.Where(r => r.Error is not null))
        {
            telemetry.FailedAttempts.Add(1);
            var setAside = await lease.RecordFailureAsync(
                message.Id, error!.Message, now + RetryDelay(message.Attempts + 1), _options.MaxAttempts, now, cancellationToken);
            if (setAside)
            {
                telemetry.SetAside.Add(1);
                LogSetAside(logger, message.Id, message.Key, message.KeySequence, message.Attempts + 1, error);
            }
            else
            {
                LogPublishFailed(logger, message.Id, message.Attempts + 1, error);
            }
        }

        return published.Count;
    }

    /// <summary>The wait after the given number of failed attempts: doubling from the first delay, up to the maximum.</summary>
    public TimeSpan RetryDelay(int failedAttempts)
    {
        var doublings = Math.Clamp(failedAttempts - 1, 0, 30);
        var delay = _options.FirstRetryDelay * Math.Pow(2, doublings);
        return delay < _options.MaxRetryDelay ? delay : _options.MaxRetryDelay;
    }

    private async Task<(PendingMessage Message, Exception? Error)> PublishAsync(PendingMessage message, CancellationToken cancellationToken)
    {
        // A producer span in the trace of the change that queued the message; the consumer continues from it.
        ActivityContext.TryParse(message.TraceParent, null, out var parent);
        using var activity = OutboxTelemetry.Source.StartActivity($"{message.Topic} publish", ActivityKind.Producer, parent);
        activity?.SetTag("messaging.system", "kafka");
        activity?.SetTag("messaging.operation.type", "publish");
        activity?.SetTag("messaging.destination.name", message.Topic);
        activity?.SetTag("messaging.message.id", message.Id.ToString());

        try
        {
            await publisher.PublishAsync(
                new OutgoingMessage(message.Id, message.Topic, message.Key, message.MessageType, message.Payload, activity?.Id ?? message.TraceParent),
                cancellationToken);
            return (message, null);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            activity?.SetStatus(ActivityStatusCode.Error, exception.Message);
            return (message, exception);
        }
    }

    /// <summary>Removes old sent messages now and then, and refreshes the backlog numbers the metrics report.</summary>
    private async Task HousekeepAsync(RelayLease lease, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        if (now >= _nextCleanup)
        {
            var removed = await lease.DeletePublishedBeforeAsync(now - _options.Retention, cancellationToken);
            if (removed > 0)
            {
                LogRemoved(logger, removed);
            }

            _nextCleanup = now + _options.CleanupInterval;
        }

        if (now >= _nextBacklog)
        {
            telemetry.Record(await lease.BacklogAsync(now, cancellationToken));
            _nextBacklog = now + BacklogInterval;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "This instance is now the active outbox relay")]
    private static partial void LogLeading(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The outbox database is unavailable; trying again shortly")]
    private static partial void LogDatabaseUnavailable(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Publishing message {MessageId} failed (attempt {Attempt}); it will be retried")]
    private static partial void LogPublishFailed(ILogger logger, Guid messageId, int attempt, Exception exception);

    [LoggerMessage(Level = LogLevel.Error,
        Message = "Message {MessageId} ({Key} #{KeySequence}) was set aside after {Attempts} failed attempts and needs an operator; see docs/operations.md")]
    private static partial void LogSetAside(ILogger logger, Guid messageId, string key, int keySequence, int attempts, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Removed {Count} sent outbox messages past their retention")]
    private static partial void LogRemoved(ILogger logger, int count);
}
