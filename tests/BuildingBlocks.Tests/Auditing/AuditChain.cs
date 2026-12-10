using System.Reflection;
using DisputePortal.BuildingBlocks.Auditing;

namespace DisputePortal.BuildingBlocks.Tests.Auditing;

/// <summary>Builds audit chains for tests and simulates changes made directly in the database.</summary>
internal static class AuditChain
{
    public static readonly Guid DisputeId = Guid.Parse("0193b6a0-0000-7000-8000-000000000001");

    public static readonly DateTimeOffset Start = new(2026, 12, 10, 10, 0, 0, TimeSpan.FromHours(2));

    /// <summary>A chain of <paramref name="length"/> linked records, numbered 1, 2, 3... like the database would.</summary>
    public static List<AuditRecord> Build(int length)
    {
        var chain = new List<AuditRecord>();
        byte[]? previous = null;

        for (var i = 1; i <= length; i++)
        {
            var record = Record(Start.AddMinutes(i), $"Step{i}", new Dictionary<string, string> { ["step"] = $"{i}" }, previous);
            SetProperty(record, nameof(AuditRecord.Seq), (long)i);
            chain.Add(record);
            previous = record.Hash;
        }

        return chain;
    }

    public static AuditRecord Record(
        DateTimeOffset occurredAt,
        string action = "DisputeSubmitted",
        IReadOnlyDictionary<string, string>? data = null,
        byte[]? prevHash = null) =>
        AuditRecord.Create(
            occurredAt,
            actorType: "Client",
            actorId: "client-123",
            action: action,
            entityType: "Dispute",
            entityId: DisputeId,
            data: data ?? new Dictionary<string, string>(),
            prevHash: prevHash);

    /// <summary>
    /// Changes a stored value without recalculating the hash, the way someone editing the row with SQL would.
    /// Audit records have no public setters, so this is the only way to produce one.
    /// </summary>
    public static void Tamper(AuditRecord record, string property, object? value) => SetProperty(record, property, value);

    private static void SetProperty(AuditRecord record, string property, object? value) =>
        typeof(AuditRecord)
            .GetProperty(property, BindingFlags.Instance | BindingFlags.Public)!
            .SetValue(record, value);
}
