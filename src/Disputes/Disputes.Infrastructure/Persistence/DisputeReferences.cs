using System.Globalization;
using DisputePortal.Disputes.Domain;
using Microsoft.EntityFrameworkCore;

namespace DisputePortal.Disputes.Infrastructure.Persistence;

/// <summary>
/// Issues human-friendly dispute references such as DSP-2026-000123, from a database sequence so they are unique across
/// every API instance. References are for people (phone calls, letters); authorisation always uses the dispute id.
/// </summary>
public static class DisputeReferences
{
    public const string SequenceName = "dispute_reference_seq";

    public static async Task<string> NextAsync(DisputesDbContext db, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var number = await db.Database
            .SqlQueryRaw<long>($"SELECT nextval('{DisputesDbContext.Schema}.{SequenceName}') AS \"Value\"")
            .SingleAsync(cancellationToken);

        return Format(now.ToOffset(SouthAfricanCalendar.Offset).Year, number);
    }

    public static string Format(int year, long number) =>
        string.Create(CultureInfo.InvariantCulture, $"DSP-{year}-{number:D6}");
}
