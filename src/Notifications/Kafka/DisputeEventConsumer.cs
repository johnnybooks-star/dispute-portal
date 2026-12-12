using System.Diagnostics;
using System.Text;
using Confluent.Kafka;
using DisputePortal.Contracts.Disputes;
using DisputePortal.Notifications.Messages;
using Microsoft.Extensions.Options;

namespace DisputePortal.Notifications.Kafka;

/// <summary>
/// Reads dispute events and hands each to <see cref="DisputeEventHandler"/>, one at a time, in partition order.
/// </summary>
/// <remarks>
/// <para>
/// An event's offset is committed only after its outcome is saved (or, for an unreadable message, after it is on the
/// dead-letter topic). A consumer that stops in between reads it again, and the handler's record of handled events
/// makes the repeat do nothing: at least once in, exactly once in effect.
/// </para>
/// <para>
/// A failure that is not the message's fault (the database or Kafka unavailable) never skips it. Its partition is
/// paused and rewound to the message, and resumed after a wait that doubles each time, so the same message is tried
/// again and nothing behind it is committed. Meanwhile the consumer keeps polling: Kafka removes a consumer that stops
/// asking for messages for longer than <c>max.poll.interval.ms</c>, and a long outage must not add rebalances on top.
/// </para>
/// </remarks>
internal sealed partial class DisputeEventConsumer(
    IServiceScopeFactory scopes,
    DeadLetterPublisher deadLetters,
    NotificationsTelemetry telemetry,
    IOptions<ConsumerOptions> options,
    TimeProvider clock,
    ILogger<DisputeEventConsumer> logger) : BackgroundService
{
    private static readonly TimeSpan FirstRetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan ConsumeErrorDelay = TimeSpan.FromSeconds(1);

    // How long one poll waits for a message. Short, so a paused partition is resumed on time.
    private static readonly TimeSpan PollTimeout = TimeSpan.FromSeconds(1);

    private readonly ConsumerOptions _options = options.Value;

    // Only the consume thread touches these: Kafka runs the rebalance handlers inside Consume, on that thread.
    private readonly Dictionary<TopicPartition, int> _failures = [];
    private readonly Dictionary<TopicPartition, DateTimeOffset> _pausedUntil = [];

    // Consume blocks its thread while it waits for messages, so the loop runs on its own thread instead of the host's.
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.Factory.StartNew(() => ConsumeAsync(stoppingToken), stoppingToken, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();

    private async Task ConsumeAsync(CancellationToken stoppingToken)
    {
        using var consumer = new ConsumerBuilder<string?, byte[]>(new ConsumerConfig(new Dictionary<string, string>(_options.Settings))
        {
            BootstrapServers = _options.BootstrapServers,
            GroupId = _options.GroupId,
            ClientId = "notifications",

            // A new group starts from the oldest event kept, so nothing published before it first ran is missed.
            AutoOffsetReset = AutoOffsetReset.Earliest,

            // Offsets are committed by hand, only after an event is handled.
            EnableAutoCommit = false,
            EnableAutoOffsetStore = false,
            PartitionAssignmentStrategy = PartitionAssignmentStrategy.CooperativeSticky,
        })
            .SetPartitionsRevokedHandler((_, partitions) => Forget(partitions.Select(p => p.TopicPartition)))
            .SetPartitionsLostHandler((_, partitions) => Forget(partitions.Select(p => p.TopicPartition)))
            .Build();

        consumer.Subscribe(_options.Topic);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                ResumeWhatIsDue(consumer);

                ConsumeResult<string?, byte[]>? result;
                try
                {
                    result = consumer.Consume(PollTimeout);
                }
                catch (ConsumeException exception) when (!exception.Error.IsFatal)
                {
                    // For example the topic does not exist yet in a fresh environment. Kafka keeps the subscription,
                    // so waiting and asking again picks the topic up once it is created.
                    LogConsumeFailed(logger, exception.Error.Code, exception.Error.Reason);
                    await Task.Delay(ConsumeErrorDelay, clock, stoppingToken);
                    continue;
                }

                if (result?.Message is null)
                {
                    continue;
                }

                if (!await TryHandleAsync(result, stoppingToken))
                {
                    WaitBeforeRetrying(consumer, result);
                    continue;
                }

                _failures.Remove(result.TopicPartition);
                try
                {
                    consumer.Commit(result);
                }
                catch (KafkaException exception) when (!exception.Error.IsFatal)
                {
                    // The partition moved to another instance while this one handled the event. The new owner reads
                    // the event again and its record of handled events makes that harmless, so this is not a failure.
                    LogCommitRefused(logger, result.Topic, result.Partition.Value, result.Offset.Value, exception.Error.Reason);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            // Leaves the group cleanly, so its partitions move to another instance at once.
            consumer.Close();
        }
    }

    /// <summary>Handles one message once. False when it failed for a reason that is not the message's fault.</summary>
    private async Task<bool> TryHandleAsync(ConsumeResult<string?, byte[]> result, CancellationToken stoppingToken)
    {
        var traceParent = Header(result.Message, DisputeEventTopics.TraceParent);
        ActivityContext.TryParse(traceParent, null, out var parent);
        using var activity = NotificationsTelemetry.Source.StartActivity($"{result.Topic} process", ActivityKind.Consumer, parent);
        activity?.SetTag("messaging.system", "kafka");
        activity?.SetTag("messaging.operation.type", "process");
        activity?.SetTag("messaging.destination.name", result.Topic);
        activity?.SetTag("messaging.message.id", Header(result.Message, DisputeEventTopics.MessageId));

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var handled = await scope.ServiceProvider.GetRequiredService<DisputeEventHandler>()
                .HandleAsync(Header(result.Message, DisputeEventTopics.Type), result.Message.Value ?? [], stoppingToken);

            if (handled.Outcome == HandleOutcome.Unreadable)
            {
                await deadLetters.PublishAsync(result, handled.Reason!, stoppingToken);
                telemetry.DeadLettered.Add(1);
                LogDeadLettered(logger, result.Topic, result.Partition.Value, result.Offset.Value, handled.Reason!);
            }

            telemetry.Handled.Add(1, new KeyValuePair<string, object?>("outcome", handled.Outcome.ToString()));
            activity?.SetTag("notifications.outcome", handled.Outcome.ToString());
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            telemetry.Retries.Add(1);
            activity?.SetStatus(ActivityStatusCode.Error, exception.GetType().Name);
            var delay = RetryDelay(_failures.GetValueOrDefault(result.TopicPartition) + 1);
            LogRetrying(logger, result.Topic, result.Partition.Value, result.Offset.Value, delay, exception);
            return false;
        }
    }

    /// <summary>Pauses the message's partition and rewinds it to the message, to be tried again after a wait.</summary>
    private void WaitBeforeRetrying(IConsumer<string?, byte[]> consumer, ConsumeResult<string?, byte[]> result)
    {
        var failures = _failures.GetValueOrDefault(result.TopicPartition) + 1;
        _failures[result.TopicPartition] = failures;
        consumer.Pause([result.TopicPartition]);
        consumer.Seek(result.TopicPartitionOffset);
        _pausedUntil[result.TopicPartition] = clock.GetUtcNow() + RetryDelay(failures);
    }

    private void ResumeWhatIsDue(IConsumer<string?, byte[]> consumer)
    {
        var now = clock.GetUtcNow();
        var due = _pausedUntil.Where(paused => paused.Value <= now).Select(paused => paused.Key).ToList();
        if (due.Count == 0)
        {
            return;
        }

        consumer.Resume(due);
        foreach (var partition in due)
        {
            _pausedUntil.Remove(partition);
        }
    }

    // A partition that moves to another instance is no longer this one's to wait on; the new owner starts afresh.
    private void Forget(IEnumerable<TopicPartition> partitions)
    {
        foreach (var partition in partitions)
        {
            _failures.Remove(partition);
            _pausedUntil.Remove(partition);
        }
    }

    /// <summary>Doubling from one second, up to a minute.</summary>
    internal static TimeSpan RetryDelay(int failures)
    {
        var delay = FirstRetryDelay * Math.Pow(2, Math.Clamp(failures - 1, 0, 30));
        return delay < MaxRetryDelay ? delay : MaxRetryDelay;
    }

    private static string? Header(Message<string?, byte[]> message, string name) =>
        message.Headers is { } headers && headers.TryGetLastBytes(name, out var value) ? Encoding.UTF8.GetString(value) : null;

    [LoggerMessage(Level = LogLevel.Error,
        Message = "Message {Topic}/{Partition}/{Offset} could not be read and was moved to the dead-letter topic: {Reason}")]
    private static partial void LogDeadLettered(ILogger logger, string topic, int partition, long offset, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading from Kafka failed ({Code}: {Reason}); trying again")]
    private static partial void LogConsumeFailed(ILogger logger, ErrorCode code, string reason);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Offset {Topic}/{Partition}/{Offset} was not committed ({Reason}); its partition has moved and the new owner will skip it")]
    private static partial void LogCommitRefused(ILogger logger, string topic, int partition, long offset, string reason);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Handling {Topic}/{Partition}/{Offset} failed; trying again in {Delay}. Nothing is skipped")]
    private static partial void LogRetrying(ILogger logger, string topic, int partition, long offset, TimeSpan delay, Exception exception);
}
