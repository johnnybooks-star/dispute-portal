using System.Globalization;
using System.Text;
using System.Text.Json;
using DisputePortal.BuildingBlocks.Auditing;

namespace DisputePortal.BuildingBlocks.Tests.Auditing;

/// <summary>
/// The .NET hash chain must reproduce test vectors computed independently with Python's standard library
/// (verify-audit-vectors.py checks the same file in CI). If both agree, an auditor can verify our chains with their
/// own tools, and a .NET upgrade that changes JSON defaults cannot silently invalidate stored hashes.
/// </summary>
public sealed class AuditHashVectorTests
{
    public static TheoryData<int> Positions() => [.. Vectors().Select(v => v.GetProperty("position").GetInt32())];

    [Theory]
    [MemberData(nameof(Positions))]
    public void Each_vector_produces_the_expected_canonical_form_and_hash(int position)
    {
        var vector = Vectors().Single(v => v.GetProperty("position").GetInt32() == position);
        var previous = vector.GetProperty("prevHash").GetString();

        var record = AuditRecord.Create(
            new AuditEntry(
                DateTimeOffset.ParseExact(vector.GetProperty("occurredAt").GetString()!, "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'",
                    CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal),
                vector.GetProperty("actorType").GetString()!,
                vector.GetProperty("actorId").GetString()!,
                vector.GetProperty("action").GetString()!,
                vector.GetProperty("entityType").GetString()!,
                vector.GetProperty("entityId").GetGuid(),
                vector.GetProperty("data").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!),
                vector.GetProperty("traceId").GetString()!),
            position,
            previous is null ? null : Convert.FromHexString(previous));

        Encoding.UTF8.GetString(AuditHash.CanonicalJson(record)).ShouldBe(vector.GetProperty("canonical").GetString());
        Convert.ToHexStringLower(record.Hash).ShouldBe(vector.GetProperty("hash").GetString());
    }

    private static List<JsonElement> Vectors()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Auditing", "audit-chain-vectors.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return [.. document.RootElement.GetProperty("records").EnumerateArray().Select(v => v.Clone())];
    }
}
