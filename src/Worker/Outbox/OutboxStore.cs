using Npgsql;

namespace DisputePortal.Worker.Outbox;

/// <summary>A message waiting to be sent, as the relay reads it.</summary>
internal sealed record PendingMessage(
    Guid Id,
    string Topic,
    string Key,
    int KeySequence,
    string MessageType,
    byte[] Payload,
    string? TraceParent,
    int Attempts);

/// <summary>How far behind the relay is: messages waiting, the oldest one's age, and messages set aside.</summary>
internal sealed record OutboxBacklog(long Pending, TimeSpan OldestPendingAge, long Failed);

/// <summary>
/// The outbox table, as the relay sees it (see OutboxSql in the disputes module for the table and its rights). The
/// relay's database role can only read the outbox, record delivery and remove sent rows, so this SQL cannot touch a
/// dispute, its timeline or its audit trail.
/// </summary>
internal sealed class OutboxStore : IAsyncDisposable
{
    private readonly NpgsqlDataSource _dataSource;

    /// <summary>
    /// Connections are not pooled. Npgsql resets a pooled connection's session only when it is next used, so a lease
    /// returned to a pool would keep the leader lock and no standby could take over. Unpooled, closing the lease ends
    /// the session and PostgreSQL releases the lock at once. The relay opens one connection per lease, so pooling
    /// would save nothing anyway.
    /// </summary>
    public OutboxStore(string connectionString)
    {
        var builder = new NpgsqlDataSourceBuilder(connectionString);
        builder.ConnectionStringBuilder.Pooling = false;
        builder.ConnectionStringBuilder.ApplicationName ??= "disputes-outbox-relay";
        _dataSource = builder.Build();
    }

    /// <summary>
    /// The PostgreSQL advisory lock that makes one relay the active one. Any fixed number works as long as nothing
    /// else uses it; this is "outbox" in ASCII.
    /// </summary>
    public const long LeaderLockKey = 0x6F7574626F78;

    /// <summary>
    /// Becomes the active relay, or returns null if another relay already is. The lock belongs to the returned
    /// lease's connection, so it ends when the lease is disposed or the connection drops, even if this process dies.
    /// </summary>
    public async Task<RelayLease?> TryLeadAsync(CancellationToken cancellationToken)
    {
        var connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock(@key)", connection);
            command.Parameters.AddWithValue("key", LeaderLockKey);
            if ((bool)(await command.ExecuteScalarAsync(cancellationToken))!)
            {
                return new RelayLease(connection);
            }
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }

        await connection.DisposeAsync();
        return null;
    }

    public ValueTask DisposeAsync() => _dataSource.DisposeAsync();
}

/// <summary>
/// The active relay's hold on the outbox. Every read and write goes through the connection that holds the leader
/// lock, so a relay that loses its connection loses the lock and its work in the same moment; it can never carry on
/// as a second active relay.
/// </summary>
internal sealed class RelayLease(NpgsqlConnection connection) : IAsyncDisposable
{
    /// <summary>
    /// The next messages to send, oldest first, at most one per key: a message is only due once every earlier
    /// message with the same key has been sent or set aside. Messages waiting out a retry delay are skipped, and so is
    /// everything behind them for the same key.
    /// </summary>
    public async Task<IReadOnlyList<PendingMessage>> NextBatchAsync(int limit, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT m.id, m.topic, m.message_key, m.key_sequence, m.message_type, convert_to(m.payload::text, 'UTF8'),
                   m.trace_parent, m.attempts
            FROM disputes.outbox_messages m
            WHERE m.published_at IS NULL AND m.failed_at IS NULL
              AND (m.next_attempt_at IS NULL OR m.next_attempt_at <= @now)
              AND NOT EXISTS (
                  SELECT 1 FROM disputes.outbox_messages earlier
                  WHERE earlier.message_key = m.message_key
                    AND earlier.key_sequence < m.key_sequence
                    AND earlier.published_at IS NULL AND earlier.failed_at IS NULL)
            ORDER BY m.position
            LIMIT @limit
            """,
            connection);
        command.Parameters.AddWithValue("now", now);
        command.Parameters.AddWithValue("limit", limit);

        var batch = new List<PendingMessage>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            batch.Add(new PendingMessage(
                reader.GetGuid(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetInt32(3),
                reader.GetString(4),
                reader.GetFieldValue<byte[]>(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.GetInt32(7)));
        }

        return batch;
    }

    /// <summary>Records that Kafka confirmed these messages.</summary>
    public async Task MarkPublishedAsync(IReadOnlyCollection<Guid> ids, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return;
        }

        await using var command = new NpgsqlCommand(
            "UPDATE disputes.outbox_messages SET published_at = @now, last_error = NULL WHERE id = ANY(@ids)",
            connection);
        command.Parameters.AddWithValue("now", now);
        command.Parameters.AddWithValue("ids", ids.ToArray());
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>
    /// Records a failed attempt and when to try again. On the last allowed attempt the message is set aside instead.
    /// Returns true when it was set aside.
    /// </summary>
    public async Task<bool> RecordFailureAsync(
        Guid id, string error, DateTimeOffset nextAttemptAt, int maxAttempts, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            UPDATE disputes.outbox_messages
            SET attempts = attempts + 1,
                last_error = left(@error, 2000),
                next_attempt_at = @next,
                failed_at = CASE WHEN attempts + 1 >= @max THEN @now END
            WHERE id = @id
            RETURNING failed_at IS NOT NULL
            """,
            connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("error", error);
        command.Parameters.AddWithValue("next", nextAttemptAt);
        command.Parameters.AddWithValue("max", maxAttempts);
        command.Parameters.AddWithValue("now", now);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    /// <summary>Removes sent messages published before <paramref name="cutoff"/>, a few thousand at a time. Returns how many.</summary>
    public async Task<int> DeletePublishedBeforeAsync(DateTimeOffset cutoff, CancellationToken cancellationToken)
    {
        // Small batches keep each transaction short, so clean-up never holds locks the relay itself is waiting for.
        const int BatchSize = 5_000;
        var total = 0;
        int deleted;
        do
        {
            await using var command = new NpgsqlCommand(
                """
                DELETE FROM disputes.outbox_messages
                WHERE id IN (
                    SELECT id FROM disputes.outbox_messages
                    WHERE published_at < @cutoff
                    ORDER BY published_at
                    LIMIT @batch)
                """,
                connection);
            command.Parameters.AddWithValue("cutoff", cutoff);
            command.Parameters.AddWithValue("batch", BatchSize);
            deleted = await command.ExecuteNonQueryAsync(cancellationToken);
            total += deleted;
        }
        while (deleted == BatchSize);

        return total;
    }

    /// <summary>Messages waiting, the age of the oldest, and messages set aside.</summary>
    public async Task<OutboxBacklog> BacklogAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT count(*) FILTER (WHERE published_at IS NULL AND failed_at IS NULL),
                   min(enqueued_at) FILTER (WHERE published_at IS NULL AND failed_at IS NULL),
                   count(*) FILTER (WHERE failed_at IS NOT NULL)
            FROM disputes.outbox_messages
            """,
            connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        var oldest = reader.IsDBNull(1) ? (DateTimeOffset?)null : reader.GetFieldValue<DateTimeOffset>(1);
        return new OutboxBacklog(
            reader.GetInt64(0),
            oldest is { } enqueued && now > enqueued ? now - enqueued : TimeSpan.Zero,
            reader.GetInt64(2));
    }

    /// <summary>Releases the leader lock by closing its connection; a standby takes over at its next attempt.</summary>
    public ValueTask DisposeAsync() => connection.DisposeAsync();
}
