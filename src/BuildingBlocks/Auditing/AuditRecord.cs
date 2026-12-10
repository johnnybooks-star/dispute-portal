namespace DisputePortal.BuildingBlocks.Auditing;

/// <summary>
/// One entry in the tamper-evident audit trail: who did what to which record, and when.
/// </summary>
/// <remarks>
/// <para>
/// Records for the same entity form a hash chain: each record's <see cref="Hash"/> covers its own content, its
/// <see cref="Position"/> and the previous record's hash. Editing, deleting, inserting or reordering a record inside a
/// chain breaks every hash after it, which <see cref="AuditHash.Verify"/> reports. The database also rejects updates,
/// deletes and truncation of the table, and allows each position in a chain only once.
/// </para>
/// <para>
/// What the chain alone cannot show: removal of the newest records, or a whole chain rewritten by someone able to
/// bypass the database's rules. Catching those needs a copy of each chain's latest hash held outside the database,
/// which is described in docs/adr/0004-dispute-rules-and-persistence.md.
/// </para>
/// </remarks>
public sealed class AuditRecord
{
    // Used by the persistence layer when loading records.
    private AuditRecord()
    {
    }

    /// <summary>Position in the audit table, assigned by the database. Orders records across all chains.</summary>
    public long Seq { get; private set; }

    /// <summary>Position in this entity's chain, starting at 1. Unique per entity in the database.</summary>
    public int Position { get; private set; }

    /// <summary>When it happened, in UTC, at microsecond precision (the precision PostgreSQL stores).</summary>
    public DateTimeOffset OccurredAt { get; private set; }

    public string ActorType { get; private set; } = string.Empty;

    public string ActorId { get; private set; } = string.Empty;

    /// <summary>What happened, for example DisputeSubmitted.</summary>
    public string Action { get; private set; } = string.Empty;

    public string EntityType { get; private set; } = string.Empty;

    public Guid EntityId { get; private set; }

    public IReadOnlyDictionary<string, string> Data { get; private set; } = new Dictionary<string, string>();

    /// <summary>The trace of the request that made the change, so the record can be matched to logs and traces.</summary>
    public string TraceId { get; private set; } = string.Empty;

    /// <summary>The previous record's hash in this entity's chain; empty for the first record.</summary>
    public byte[]? PrevHash { get; private set; }

    /// <summary>SHA-256 of <see cref="PrevHash"/> followed by the canonical JSON of this record.</summary>
    public byte[] Hash { get; private set; } = [];

    /// <summary>Creates the record at <paramref name="position"/> in its chain and calculates its hash.</summary>
    /// <param name="entry">What happened, to what, and who did it.</param>
    /// <param name="position">1 for an entity's first record, then one more than the previous record.</param>
    /// <param name="prevHash">The previous record's hash, or null for the first record.</param>
    public static AuditRecord Create(AuditEntry entry, int position, byte[]? prevHash)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentOutOfRangeException.ThrowIfLessThan(position, 1);
        if ((position == 1) != (prevHash is null))
        {
            throw new ArgumentException("Only the first record in a chain has no previous hash.", nameof(prevHash));
        }

        var record = new AuditRecord
        {
            Position = position,
            OccurredAt = TruncateToMicroseconds(entry.OccurredAt.ToUniversalTime()),
            ActorType = entry.ActorType,
            ActorId = entry.ActorId,
            Action = entry.Action,
            EntityType = entry.EntityType,
            EntityId = entry.EntityId,
            Data = entry.Data,
            TraceId = entry.TraceId,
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

/// <summary>The content of an audit record before it is placed in a chain.</summary>
/// <param name="OccurredAt">When it happened.</param>
/// <param name="ActorType">Client, Agent, Supervisor or System.</param>
/// <param name="ActorId">Who did it.</param>
/// <param name="Action">What happened, for example DisputeSubmitted.</param>
/// <param name="EntityType">The kind of record changed, for example Dispute.</param>
/// <param name="EntityId">The record changed.</param>
/// <param name="Data">Details as text values. Must not contain free text with personal information.</param>
/// <param name="TraceId">The W3C trace id of the request, or empty when there is none.</param>
public sealed record AuditEntry(
    DateTimeOffset OccurredAt,
    string ActorType,
    string ActorId,
    string Action,
    string EntityType,
    Guid EntityId,
    IReadOnlyDictionary<string, string> Data,
    string TraceId);
