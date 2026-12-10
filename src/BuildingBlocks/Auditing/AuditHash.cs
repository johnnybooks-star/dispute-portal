using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace DisputePortal.BuildingBlocks.Auditing;

/// <summary>Calculates and verifies the hashes that chain audit records together.</summary>
public static class AuditHash
{
    /// <summary>SHA-256 of the previous hash followed by the record's canonical JSON.</summary>
    public static byte[] Compute(AuditRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var content = CanonicalJson(record);
        var previous = record.PrevHash ?? [];

        var buffer = new byte[previous.Length + content.Length];
        previous.CopyTo(buffer, 0);
        content.CopyTo(buffer, previous.Length);
        return SHA256.HashData(buffer);
    }

    /// <summary>
    /// The record as JSON with properties in alphabetical order and no whitespace. The same record always produces the
    /// same bytes, even after a round trip through PostgreSQL's jsonb type, which reorders keys.
    /// </summary>
    /// <remarks>
    /// This format is part of every stored hash. Changing it, even reordering two properties, makes every existing
    /// chain fail verification, so <c>AuditHashTests</c> pins it to a known value.
    /// </remarks>
    public static byte[] CanonicalJson(AuditRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteString("action", record.Action);
            json.WriteString("actorId", record.ActorId);
            json.WriteString("actorType", record.ActorType);
            json.WriteStartObject("data");
            foreach (var (key, value) in record.Data.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                json.WriteString(key, value);
            }

            json.WriteEndObject();
            json.WriteString("entityId", record.EntityId.ToString("D"));
            json.WriteString("entityType", record.EntityType);
            json.WriteString("occurredAt", record.OccurredAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture));
            json.WriteEndObject();
        }

        return stream.ToArray();
    }

    /// <summary>
    /// Checks one entity's chain, given in order. Reports the first record whose content was changed or whose link to
    /// the previous record is broken (for example because a record was deleted or inserted).
    /// </summary>
    public static AuditVerification Verify(IReadOnlyList<AuditRecord> chain)
    {
        ArgumentNullException.ThrowIfNull(chain);
        byte[]? expectedPrevious = null;

        foreach (var record in chain)
        {
            if (!SameBytes(record.PrevHash, expectedPrevious))
            {
                return AuditVerification.Broken(record.Seq, "The link to the previous record does not match.");
            }

            if (!SameBytes(Compute(record), record.Hash))
            {
                return AuditVerification.Broken(record.Seq, "The record's content does not match its hash.");
            }

            expectedPrevious = record.Hash;
        }

        return AuditVerification.Intact;
    }

    private static bool SameBytes(byte[]? left, byte[]? right) =>
        (left is null || left.Length == 0) ? right is null || right.Length == 0 : right is not null && left.AsSpan().SequenceEqual(right);
}

/// <summary>The result of verifying an audit chain.</summary>
/// <param name="IsIntact">True when every record and link checks out.</param>
/// <param name="FirstBrokenSeq">The first record that failed, when the chain is broken.</param>
/// <param name="Problem">What was wrong with that record.</param>
public sealed record AuditVerification(bool IsIntact, long? FirstBrokenSeq, string? Problem)
{
    public static AuditVerification Intact { get; } = new(true, null, null);

    public static AuditVerification Broken(long seq, string problem) => new(false, seq, problem);
}
