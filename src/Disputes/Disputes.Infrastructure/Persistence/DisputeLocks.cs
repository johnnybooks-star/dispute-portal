using Microsoft.EntityFrameworkCore;

namespace DisputePortal.Disputes.Infrastructure.Persistence;

/// <summary>
/// Locks one dispute's row with <c>FOR UPDATE</c> for the rest of the transaction, the one thing the change tracker
/// can't express. It only reads and locks: whatever changes the dispute is made through the domain and saved through
/// the change tracker, so it is recorded on the timeline and audited like any other change.
/// </summary>
internal static class DisputeLocks
{
    /// <summary>The dispute's version once it is locked, or null if there is no such dispute.</summary>
    public static async Task<int?> LockAsync(DisputesDbContext db, Guid disputeId, CancellationToken cancellationToken)
    {
        var versions = await db.Database.SqlQuery<int>($"""
            SELECT version AS "Value"
              FROM disputes.disputes
             WHERE id = {disputeId}
               FOR UPDATE
            """).ToListAsync(cancellationToken);
        return versions is [var version] ? version : null;
    }
}
