using DisputePortal.Disputes.Application;
using DisputePortal.Disputes.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DisputePortal.Disputes.Infrastructure.Persistence;

/// <summary>
/// Disputes in PostgreSQL. Every query filters by the client as well as the dispute, so a client can only ever read or
/// change their own disputes, whatever id they send.
/// </summary>
internal sealed class DisputeStore(DisputesDbContext db) : IDisputeStore
{
    public Task<Dispute?> FindAsync(Guid customerId, Guid disputeId, CancellationToken cancellationToken) =>
        db.Disputes
            .Include(d => d.Events).Include(d => d.Evidence)
            .SingleOrDefaultAsync(d => d.Id == disputeId && d.CustomerId == customerId, cancellationToken);

    public Task<Dispute?> FindBySubmissionKeyAsync(Guid customerId, string key, CancellationToken cancellationToken) =>
        db.Disputes
            .AsNoTracking()
            .Include(d => d.Events).Include(d => d.Evidence)
            .SingleOrDefaultAsync(d => d.CustomerId == customerId && d.IdempotencyKey == key, cancellationToken);

    public async Task<IReadOnlyList<Dispute>> ListAsync(Guid customerId, CancellationToken cancellationToken) =>
        await db.Disputes
            .AsNoTracking()
            .Where(d => d.CustomerId == customerId)
            .OrderByDescending(d => d.CreatedAt)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<OpenDispute>> ListOpenAsync(Guid customerId, CancellationToken cancellationToken) =>
        await db.Disputes
            .AsNoTracking()
            .Where(d => d.CustomerId == customerId && !DisputeTransitions.InactiveStatuses.Contains(d.Status))
            .Select(d => new OpenDispute(d.TransactionId, d.Id, d.Reference))
            .ToListAsync(cancellationToken);

    public Task<string> NextReferenceAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        DisputeReferences.NextAsync(db, now, cancellationToken);

    public void Add(Dispute dispute) => db.Disputes.Add(dispute);

    public Task<Dispute?> FindForStaffAsync(Guid disputeId, CancellationToken cancellationToken) =>
        db.Disputes.Include(d => d.Events).Include(d => d.Evidence).SingleOrDefaultAsync(d => d.Id == disputeId, cancellationToken);

    public async Task<StaffWork> ListWorkAsync(StaffMember staff, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(staff);
        var open = db.Disputes.AsNoTracking();

        // The same order and filter as the queue index (ix_disputes_queue), so the list matches what "take the next
        // case" hands out.
        var unassigned = await open
            .Where(d => d.AssignedAgentId == null && (d.Status == DisputeStatus.Submitted || d.Status == DisputeStatus.Appealed))
            .OrderByDescending(d => d.Priority).ThenBy(d => d.SlaDueAt)
            .Take(limit).ToListAsync(cancellationToken);
        var mine = await open
            .Where(d => d.AssignedAgentId == staff.Id && d.Status == DisputeStatus.InReview)
            .OrderBy(d => d.SlaDueAt)
            .Take(limit).ToListAsync(cancellationToken);

        // Four eyes: a supervisor is not shown a credit they asked for or worked on. Approving checks this again.
        var approvals = staff.Role != StaffRole.Supervisor
            ? []
            : await open
                .Where(d => d.Status == DisputeStatus.PendingApproval
                    && d.ApprovalRequestedBy != staff.Id && d.AssignedAgentId != staff.Id)
                .OrderBy(d => d.SlaDueAt)
                .Take(limit).ToListAsync(cancellationToken);
        var waiting = await open
            .Where(d => d.Status == DisputeStatus.AwaitingClientInfo)
            .OrderBy(d => d.ClientInfoDueAt)
            .Take(limit).ToListAsync(cancellationToken);

        return new StaffWork(unassigned, mine, approvals, waiting);
    }

    public async Task<Dispute?> ClaimNextAsync(Guid agentId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // The row stays locked until the claim is saved, so agents claiming at once skip it and take the next one.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await DisputeQueue.LockNextAsync(db, agentId, cancellationToken) is not { } id)
        {
            return null;
        }

        var dispute = await db.Disputes.Include(d => d.Events).Include(d => d.Evidence).SingleAsync(d => d.Id == id, cancellationToken);
        dispute.Claim(agentId, now);
        await SaveAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return dispute;
    }

    public async Task<IDisputeHold> HoldAsync(Guid disputeId, int expectedVersion, CancellationToken cancellationToken)
    {
        // The row lock lasts until the transaction ends, so saves made during the hold are part of it, and any other
        // change to this dispute waits at its own save (or its own hold) until then.
        var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            if (await DisputeLocks.LockAsync(db, disputeId, cancellationToken) != expectedVersion)
            {
                throw new DisputeChangedException(
                    "This dispute has changed since you opened it. Please look at the latest version and try again.");
            }

            return new Hold(transaction);
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    private sealed class Hold(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction) : IDisputeHold
    {
        public Task CommitAsync(CancellationToken cancellationToken) => transaction.CommitAsync(cancellationToken);

        public ValueTask DisposeAsync() => transaction.DisposeAsync();
    }

    public async Task<IReadOnlyList<Dispute>> ListDueForSweepAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        await db.Disputes
            .Include(d => d.Events).Include(d => d.Evidence)
            .Where(d => (d.Status == DisputeStatus.AwaitingClientInfo && d.ClientInfoDueAt < now)
                || (d.Status == DisputeStatus.Declined && (d.AppealedAt != null || d.DeclinedAt < now.AddDays(-1))))
            .ToListAsync(cancellationToken);

    public async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            throw new DisputeChangedException(
                "This dispute has changed since you opened it. Please look at the latest version and try again.", exception);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation,
                ConstraintName: "ux_disputes_idempotency_key",
            })
        {
            throw new SubmissionKeyTakenException("A dispute was already lodged with this Idempotency-Key.", exception);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation,
                ConstraintName: "ux_disputes_open_per_client_transaction",
            })
        {
            // Two submissions raced and the other one won. Tell the client which dispute is already open.
            var added = db.ChangeTracker.Entries<Dispute>().Single(e => e.State == EntityState.Added).Entity;
            var existing = await db.Disputes
                .AsNoTracking()
                .Where(d => d.TransactionId == added.TransactionId && d.CustomerId == added.CustomerId
                    && !DisputeTransitions.InactiveStatuses.Contains(d.Status))
                .Select(d => new OpenDispute(d.TransactionId, d.Id, d.Reference))
                .FirstOrDefaultAsync(cancellationToken);

            throw existing is null
                ? new DisputeAlreadyOpenException("This transaction already has an open dispute.", exception)
                : new DisputeAlreadyOpenException(existing);
        }
    }
}
