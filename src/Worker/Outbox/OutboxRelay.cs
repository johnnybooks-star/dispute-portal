using System.Diagnostics;
using Microsoft.Extensions.Options;
using Npgsql;

namespace DisputePortal.Worker.Outbox;

/// <summary>What one round of the relay did.</summary>
/// <param name="Published">Messages Kafka confirmed.</param>
/// <param name="Rejected">Messages Kafka refused for a reason of their own; each attempt counts towards setting it aside.</param>
/// <param name="KafkaUnavailable">
/// At least one message could not be sent because Kafka could not be reached or is misconfigured. Those messages were
/// left exactly as they were.
/// </param>
internal sealed record RoundResult(int Published, int Rejected, bool KafkaUnavailable);

/// <summary>
/// Publishes the outbox to Kafka (ADR-0005). Every instance runs this, but only the one holding the leader lock works;
/// the others wait as standbys and take over within <see cref="OutboxRelayOptions.StandbyDelay"/> of the lock being
/// released.
/// </summary>
/// <remarks>
/// <para>
/// Each round reads the next messages, at most one per dispute, publishes them together, and records each result.
/// A message is marked sent only after Kafka confirms it, so delivery is at least once: a relay that stops between
/// the two sends it again, and consumers ignore the repeat by its id.
/// </para>
/// <para>
/// Two kinds of failure are treated differently. When Kafka is unavailable or misconfigured, no message is at fault:
/// nothing is recorded against the messages, and the relay pauses with a growing wait until Kafka is back, so an
/// outage of any length sets nothing aside and changes no order. When Kafka refuses a message itself, that message
/// waits with its own growing delay, holding back only its own dispute, and after its last attempt it is set aside
/// for an operator.
/// </para>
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
    private int _unavailableRounds;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var lease = await store.TryLeadAsync(stoppingToken);
                if (lease is null)
                {
                    await RefreshBacklogAsync(stoppingToken);
                    await Task.Delay(_options.StandbyDelay, clock, stoppingToken);
                    continue;
                }

                telemetry.SetActive(true);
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
            finally
            {
                telemetry.SetActive(false);
            }
        }
    }

    /// <summary>Works as the active relay until stopped or until the lease's connection fails.</summary>
    private async Task LeadAsync(RelayLease lease, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var round = await RunOnceAsync(lease, stoppingToken);
            await HousekeepAsync(lease, stoppingToken);
            await Task.Delay(NextRoundDelay(round), clock, stoppingToken);
        }
    }

    /// <summary>
    /// One round: reads the messages that are due, publishes them, and records each result. Messages in one round
    /// belong to different disputes, so publishing them together keeps each dispute's order.
    /// </summary>
    public async Task<RoundResult> RunOnceAsync(RelayLease lease, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lease);

        var batch = await lease.NextBatchAsync(_options.BatchSize, clock.GetUtcNow(), cancellationToken);
        if (batch.Count == 0)
        {
            return new RoundResult(0, 0, false);
        }

        var results = await Task.WhenAll(batch.Select(message => PublishAsync(message, cancellationToken)));

        var now = clock.GetUtcNow();
        var published = results.Where(r => r.Error is null).Select(r => r.Message.Id).ToList();
        await lease.MarkPublishedAsync(published, now, cancellationToken);
        telemetry.Published.Add(published.Count);

        var rejected = results.Where(r => r.Error is MessageRejectedException).ToList();
        foreach (var (message, error) in rejected)
        {
            telemetry.Rejected.Add(1);
            var attempt = message.Attempts + 1;
            var setAside = await lease.RecordFailureAsync(
                message.Id, error!.Message, now + RetryDelay(attempt), _options.MaxAttempts, now, cancellationToken);
            if (setAside)
            {
                telemetry.SetAside.Add(1);
                LogSetAside(logger, message.Id, message.Key, message.KeySequence, attempt, error);
            }
            else
            {
                LogRejected(logger, message.Id, attempt, error);
            }
        }

        // Kafka unavailable: nothing is recorded against these messages. They stay first in line for their disputes.
        var unavailable = results.FirstOrDefault(r => r.Error is { } error && error is not MessageRejectedException).Error;
        if (unavailable is not null)
        {
            telemetry.UnavailableRounds.Add(1);
        }

        return new RoundResult(published.Count, rejected.Count, unavailable is not null);
    }

    /// <summary>
    /// How long to wait before the next round. Straight on while there is work; the idle delay when there is none;
    /// and, while Kafka is unavailable, a wait that doubles each round up to the maximum, so an outage is not hammered.
    /// </summary>
    public TimeSpan NextRoundDelay(RoundResult round)
    {
        ArgumentNullException.ThrowIfNull(round);

        if (round.KafkaUnavailable)
        {
            if (_unavailableRounds++ == 0)
            {
                LogKafkaUnavailable(logger);
            }

            return RetryDelay(_unavailableRounds);
        }

        if (_unavailableRounds > 0)
        {
            LogKafkaBack(logger, _unavailableRounds);
            _unavailableRounds = 0;
        }

        return round.Published + round.Rejected > 0 ? TimeSpan.Zero : _options.IdleDelay;
    }

    /// <summary>The wait after the given number of failures in a row: doubling from the first delay, up to the maximum.</summary>
    public TimeSpan RetryDelay(int failures)
    {
        var doublings = Math.Clamp(failures - 1, 0, 30);
        var delay = _options.FirstRetryDelay * Math.Pow(2, doublings);
        return delay < _options.MaxRetryDelay ? delay : _options.MaxRetryDelay;
    }

    /// <summary>
    /// Refreshes the backlog numbers the metrics report. Every instance does this, the active relay and the standbys,
    /// so the lag keeps being reported, and keeps growing, even when no relay is working.
    /// </summary>
    public async Task RefreshBacklogAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        if (now < _nextBacklog)
        {
            return;
        }

        telemetry.Record(await store.BacklogAsync(cancellationToken));
        _nextBacklog = now + BacklogInterval;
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

    /// <summary>Removes old sent messages now and then, and refreshes the backlog numbers.</summary>
    private async Task HousekeepAsync(RelayLease lease, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        if (now >= _nextCleanup)
        {
            var removed = await lease.DeleteSentOlderThanAsync(_options.Retention, cancellationToken);
            if (removed > 0)
            {
                LogRemoved(logger, removed);
            }

            _nextCleanup = now + _options.CleanupInterval;
        }

        await RefreshBacklogAsync(cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "This instance is now the active outbox relay")]
    private static partial void LogLeading(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The outbox database is unavailable; trying again shortly")]
    private static partial void LogDatabaseUnavailable(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Kafka is unavailable; pausing. Messages are kept as they are and will go out in order when it is back")]
    private static partial void LogKafkaUnavailable(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Kafka is available again after {Rounds} paused rounds")]
    private static partial void LogKafkaBack(ILogger logger, int rounds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Kafka refused message {MessageId} (attempt {Attempt}); it will be retried")]
    private static partial void LogRejected(ILogger logger, Guid messageId, int attempt, Exception exception);

    [LoggerMessage(Level = LogLevel.Error,
        Message = "Message {MessageId} ({Key} #{KeySequence}) was set aside after {Attempts} refusals and needs an operator; see docs/operations.md")]
    private static partial void LogSetAside(ILogger logger, Guid messageId, string key, int keySequence, int attempts, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Removed {Count} sent outbox messages past their retention")]
    private static partial void LogRemoved(ILogger logger, int count);
}
