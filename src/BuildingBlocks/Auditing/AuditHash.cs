using System.Globalization;
using System.Security.Cryptography;
using System.Text;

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
    /// The record as canonical JSON, encoded as UTF-8: properties in alphabetical order, no whitespace, and strings
    /// escaped the way RFC 8785 (JSON Canonicalization Scheme) does it. The same record always produces the same
    /// bytes, even after a round trip through PostgreSQL's jsonb type, which reorders keys.
    /// </summary>
    /// <remarks>
    /// This format is part of every stored hash, so it must never change. It is deliberately independent of any JSON
    /// library's defaults, and an auditor can reproduce it with standard tools: in Python,
    /// <c>json.dumps(record, sort_keys=True, ensure_ascii=False, separators=(",", ":")).encode("utf-8")</c>.
    /// The test vectors in tests/BuildingBlocks.Tests/Auditing are checked by both implementations in CI.
    /// </remarks>
    public static byte[] CanonicalJson(AuditRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var json = new StringBuilder(256);

        json.Append('{');
        AppendProperty(json, "action", record.Action).Append(',');
        AppendProperty(json, "actorId", record.ActorId).Append(',');
        AppendProperty(json, "actorType", record.ActorType).Append(',');

        json.Append("\"data\":{");
        var first = true;
        foreach (var (key, value) in record.Data.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (!first)
            {
                json.Append(',');
            }

            AppendProperty(json, key, value);
            first = false;
        }

        json.Append("},");
        AppendProperty(json, "entityId", record.EntityId.ToString("D")).Append(',');
        AppendProperty(json, "entityType", record.EntityType).Append(',');
        AppendProperty(json, "occurredAt",
            record.OccurredAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture)).Append(',');
        json.Append("\"position\":").Append(record.Position.ToString(CultureInfo.InvariantCulture)).Append(',');
        AppendProperty(json, "traceId", record.TraceId);
        json.Append('}');

        return Encoding.UTF8.GetBytes(json.ToString());
    }

    /// <summary>
    /// Checks one entity's chain, given in order. Reports the first record whose content was changed, whose position
    /// is out of sequence, or whose link to the previous record is broken (for example because a record was deleted).
    /// </summary>
    public static AuditVerification Verify(IReadOnlyList<AuditRecord> chain)
    {
        ArgumentNullException.ThrowIfNull(chain);
        byte[]? expectedPrevious = null;
        var expectedPosition = 1;

        foreach (var record in chain)
        {
            if (record.Position != expectedPosition)
            {
                return AuditVerification.Broken(record.Seq, "The record is out of sequence in its chain.");
            }

            if (!SameBytes(record.PrevHash, expectedPrevious))
            {
                return AuditVerification.Broken(record.Seq, "The link to the previous record does not match.");
            }

            if (!SameBytes(Compute(record), record.Hash))
            {
                return AuditVerification.Broken(record.Seq, "The record's content does not match its hash.");
            }

            expectedPrevious = record.Hash;
            expectedPosition++;
        }

        return AuditVerification.Intact;
    }

    private static StringBuilder AppendProperty(StringBuilder json, string name, string value)
    {
        AppendString(json, name);
        json.Append(':');
        AppendString(json, value);
        return json;
    }

    // RFC 8785 string escaping: only the quotation mark, the backslash and control characters are escaped, using the
    // short forms where JSON has them. Every other character, including non-ASCII, is written as itself.
    private static void AppendString(StringBuilder json, string value)
    {
        json.Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '"':
                    json.Append("\\\"");
                    break;
                case '\\':
                    json.Append("\\\\");
                    break;
                case '\b':
                    json.Append("\\b");
                    break;
                case '\f':
                    json.Append("\\f");
                    break;
                case '\n':
                    json.Append("\\n");
                    break;
                case '\r':
                    json.Append("\\r");
                    break;
                case '\t':
                    json.Append("\\t");
                    break;
                case < ' ':
                    json.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    break;
                default:
                    json.Append(c);
                    break;
            }
        }

        json.Append('"');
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
