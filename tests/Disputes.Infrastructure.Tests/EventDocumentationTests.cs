using System.Reflection;
using System.Text.RegularExpressions;
using DisputePortal.Disputes.Domain;

namespace DisputePortal.Disputes.Infrastructure.Tests;

/// <summary>
/// The event types consumers read about in docs/events are the ones the disputes service records. A consumer who
/// filtered on a documented name that is never sent would miss every event.
/// </summary>
public sealed partial class EventDocumentationTests
{
    private static readonly string[] Recorded = [.. typeof(DisputeEventTypes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(field => field.IsLiteral)
        .Select(field => (string)field.GetRawConstantValue()!)];

    [Fact]
    public void Every_recorded_event_type_is_documented()
    {
        Recorded.ShouldNotBeEmpty();
        Recorded.Except(DocumentedTypes()).ShouldBeEmpty();
    }

    [Fact]
    public void Every_documented_event_type_is_recorded() =>
        DocumentedTypes().Except(Recorded).ShouldBeEmpty();

    /// <summary>The first column of each row in the guide's event type table.</summary>
    private static List<string> DocumentedTypes()
    {
        var guide = File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "events", "README.md"));
        var table = guide[guide.IndexOf("## Event types", StringComparison.Ordinal)..];
        table = table[..table.IndexOf("\n## ", 3, StringComparison.Ordinal)];
        return [.. TableRow().Matches(table).Select(match => match.Groups["type"].Value)];
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "DisputePortal.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("DisputePortal.slnx not found.");
    }

    [GeneratedRegex(@"^\| `(?<type>[A-Z][A-Za-z]+)` \|", RegexOptions.Multiline)]
    private static partial Regex TableRow();
}
