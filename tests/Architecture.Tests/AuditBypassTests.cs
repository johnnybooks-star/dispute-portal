using System.Text.RegularExpressions;

namespace DisputePortal.Architecture.Tests;

/// <summary>
/// The audit trail is written when tracked entities are saved. Set-based updates, raw SQL and direct database commands
/// skip the change tracker, so they would change data without an audit record. They are not allowed anywhere in the
/// source code, except in the files listed in <see cref="Allowed"/>, each with its reason.
/// </summary>
public sealed partial class AuditBypassTests
{
    [Fact]
    public void No_source_file_uses_set_based_updates_or_raw_sql()
    {
        var offenders = SourceFiles()
            .Where(file => !Allowed.ContainsKey(file.Name))
            .SelectMany(file => File.ReadLines(file.FullName)
                .Select((line, index) => (Line: line, Number: index + 1))
                .Where(entry => Bypass().IsMatch(entry.Line))
                .Select(entry => $"{RepoFiles.Relative(file)}:{entry.Number}: {entry.Line.Trim()}"))
            .ToList();

        offenders.ShouldBeEmpty();
    }

    [Fact]
    public void The_scan_reads_the_persistence_code()
    {
        // Proves the scan sees real files: without this, a broken file search would find nothing and the test above
        // would pass for the wrong reason.
        SourceFiles().ShouldContain(file => file.Name == "DisputesDbContext.cs");
    }

    [Theory]
    [InlineData("await db.Disputes.Where(d => d.Status == s).ExecuteUpdateAsync(u => u.SetProperty(d => d.Status, x));")]
    [InlineData("db.Disputes.ExecuteDelete();")]
    [InlineData("db.Database.ExecuteSqlRaw(sql);")]
    [InlineData("db.Disputes.FromSqlRaw(\"SELECT * FROM disputes.disputes\");")]
    [InlineData("db.Database.SqlQueryRaw<long>(sql);")]
    [InlineData("await db.Database.ExecuteSqlAsync($\"UPDATE disputes.disputes SET status = 'Upheld'\");")]
    [InlineData("db.Database.ExecuteSqlInterpolated($\"DELETE FROM x\");")]
    [InlineData("db.Disputes.FromSql($\"SELECT * FROM disputes.disputes\");")]
    [InlineData("db.Database.SqlQuery<long>($\"SELECT 1\");")]
    [InlineData("using var command = db.Database.GetDbConnection().CreateCommand();")]
    [InlineData("using var command = new NpgsqlCommand(sql, connection);")]
    [InlineData("var source = NpgsqlDataSource.Create(connectionString);")]
    public void The_scan_recognises_each_banned_call(string line) => Bypass().IsMatch(line).ShouldBeTrue();

    private static IEnumerable<FileInfo> SourceFiles()
    {
        var obj = $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}";
        var bin = $"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}";
        return new DirectoryInfo(RepoFiles.Resolve("src"))
            .EnumerateFiles("*.cs", SearchOption.AllDirectories)
            .Where(file => !file.FullName.Contains(obj, StringComparison.Ordinal)
                && !file.FullName.Contains(bin, StringComparison.Ordinal));
    }

    // Files that may run SQL directly, each with the reason it cannot bypass the audit trail. Keep the list short.
    private static readonly Dictionary<string, string> Allowed = new(StringComparer.Ordinal)
    {
        ["DisputeReferences.cs"] = "Reads the next value of the reference sequence with a fixed query.",
        ["PersistenceRegistration.cs"] = "Takes and releases the migration advisory lock with fixed statements; no table is read or written.",
        ["NotificationsPersistence.cs"] = "Takes and releases the migration advisory lock with fixed statements; no table is read or written.",
        ["DisputeQueue.cs"] = "Selects and locks the next case's id with FOR UPDATE SKIP LOCKED; the claim itself goes through "
            + "the domain and the change tracker, so it is audited.",
        ["DisputeLocks.cs"] = "Reads and locks one dispute's version with FOR UPDATE; the change made while it is held goes "
            + "through the domain and the change tracker, so it is audited.",
        ["SlaSweeper.cs"] = "Takes and releases the sweep advisory lock with fixed statements; the sweep's changes go through "
            + "the domain and the change tracker.",
        ["NotificationSender.cs"] = "Sends the notifications outbox. Its role can update a message's delivery columns only, in "
            + "its own schema, which has no audit trail, and cannot read or change disputes (NotificationsPermissionTests).",
        ["OutboxStore.cs"] = "The outbox relay. Its database role can read the outbox and record delivery, and has no right to "
            + "read or change disputes, the timeline or the audit trail (DatabasePermissionTests).",
    };

    [GeneratedRegex(@"\b(ExecuteUpdate|ExecuteDelete|ExecuteSql|FromSql|SqlQuery)\w*\s*[<(]|\b(NpgsqlCommand|NpgsqlDataSource|GetDbConnection|CreateCommand)\b")]
    private static partial Regex Bypass();
}
