using DisputePortal.Disputes.Domain;
using Microsoft.EntityFrameworkCore;

namespace DisputePortal.Disputes.Infrastructure.Persistence;

/// <summary>
/// Picks the next unassigned case for an agent with <c>FOR UPDATE SKIP LOCKED</c>, the one thing the change tracker
/// can't express. It only reads and locks an id: the claim itself is made through the domain and saved through the
/// change tracker, so it is recorded on the timeline and audited like any other change.
/// </summary>
internal static class DisputeQueue
{
    public static async Task<Guid?> LockNextAsync(DisputesDbContext db, Guid agentId, CancellationToken cancellationToken)
    {
        // Clients in hardship first, then the earliest resolution date: the same order as ix_disputes_queue. An appeal
        // never goes to an agent who declined the dispute or rejected its credit.
        var ids = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value"
              FROM disputes.disputes
             WHERE assigned_agent_id IS NULL
               AND status IN ('Submitted', 'Appealed')
               AND (status <> 'Appealed'
                    OR ((declined_by_agent_id IS NULL OR declined_by_agent_id <> {agentId})
                        AND (approval_decided_by IS NULL OR approval_decided_by <> {agentId})))
             ORDER BY priority DESC, sla_due_at
             LIMIT 1
               FOR UPDATE SKIP LOCKED
            """).ToListAsync(cancellationToken);

        return ids.Count == 0 ? null : ids[0];
    }
}
