namespace DisputePortal.BuildingBlocks.Auditing;

/// <summary>
/// One entry in the tamper-evident audit trail: who did what to which record, and when.
/// </summary>
/// <remarks>
/// Records for the same entity form a hash chain: each record's <see cref="Hash"/> covers its own content and the
/// previous record's hash. Changing or deleting any record breaks every hash after it, which
/// <see cref="AuditHash.Verify"/> detects. The database also rejects updates and deletes on the table.
/// </remarks>
public sealed class AuditRecord
{
    // Used by the persistence layer when loading records.
    private AuditRecord()
    {
    }

    /// <summary>Position in the audit table, assigned by the database. Orders records within a chain.</summary>
    public long Seq { get; private set; }

    /// <summary>When it happened, in UTC, at microsecond precision (the precision PostgreSQL stores).</summary>
    public DateTimeOffset OccurredAt { get; private set; }

    public string ActorType { get; private set; } = string.Empty;

    public string ActorId { get; private set; } = string.Empty;

    /// <summary>What happened, for example DisputeSubmitted.</summary>
    public string Action { get; private set; } = string.Empty;

    public string EntityType { get; private set; } = string.Empty;

    public Guid EntityId { get; private set; }

    public IReadOnlyDictionary<string, string> Data { get; private set; } = new Dictionary<string, string>();

    /// <summary>The previous record's hash in this entity's chain; empty for the first record.</summary>
    public byte[]? PrevHash { get; private set; }

    /// <summary>SHA-256 of <see cref="PrevHash"/> followed by the canonical JSON of this record.</summary>
    public byte[] Hash { get; private set; } = [];

    /// <summary>Creates a record linked to the previous one and calculates its hash.</summary>
    public static AuditRecord Create(
        DateTimeOffset occurredAt,
        string actorType,
        string actorId,
        string action,
        string entityType,
        Guid entityId,
        IReadOnlyDictionary<string, string> data,
        byte[]? prevHash)
    {
        var record = new AuditRecord
        {
            OccurredAt = TruncateToMicroseconds(occurredAt.ToUniversalTime()),
            ActorType = actorType,
            ActorId = actorId,
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            Data = data,
            PrevHash = prevHash,
        };

        record.Hash = AuditHash.Compute(record);
        return record;
    }

    // .NET keeps time in 100-nanosecond ticks but PostgreSQL stores microseconds. Truncating before hashing means
    // the stored value, read back later, produces exactly the same hash.
    private static DateTimeOffset TruncateToMicroseconds(DateTimeOffset value) =>
        new(value.Ticks - (value.Ticks % TimeSpan.TicksPerMicrosecond), TimeSpan.Zero);
}
