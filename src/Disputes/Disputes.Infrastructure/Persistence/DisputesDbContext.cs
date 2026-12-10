using DisputePortal.BuildingBlocks.Auditing;
using DisputePortal.Disputes.Domain;
using Microsoft.EntityFrameworkCore;

namespace DisputePortal.Disputes.Infrastructure.Persistence;

/// <summary>
/// The disputes database. Saving changes also writes the audit trail: every new timeline event gets an audit record,
/// chained to the dispute's previous record, in the same transaction. No code path can change a dispute without
/// auditing it.
/// </summary>
public sealed class DisputesDbContext(DbContextOptions<DisputesDbContext> options) : DbContext(options)
{
    /// <summary>The module's PostgreSQL schema. Keeps its tables separate from other modules sharing a database.</summary>
    public const string Schema = "disputes";

    /// <summary>Database role granted to the running application. Created by the first migration.</summary>
    public const string AppRole = "disputes_app";

    public DbSet<Dispute> Disputes => Set<Dispute>();

    public DbSet<DisputeEvent> DisputeEvents => Set<DisputeEvent>();

    public DbSet<AuditRecord> AuditRecords => Set<AuditRecord>();

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        await AddAuditRecordsAsync(cancellationToken);
        return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>Not supported: the audit trail is written with an asynchronous query, so always use SaveChangesAsync.</summary>
    public override int SaveChanges(bool acceptAllChangesOnSuccess) =>
        throw new NotSupportedException("Use SaveChangesAsync so the audit trail is written.");

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcDateTimeOffsetConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.HasSequence<long>(DisputeReferences.SequenceName);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(DisputesDbContext).Assembly);
    }

    private async Task AddAuditRecordsAsync(CancellationToken cancellationToken)
    {
        var changedDisputes = ChangeTracker.Entries<Dispute>()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified)
            .ToList();

        foreach (var entry in changedDisputes)
        {
            var dispute = entry.Entity;

            // The dispute's own event list keeps the order in which things happened.
            var newEvents = dispute.Events.Where(e => Entry(e).State == EntityState.Added).ToList();
            if (newEvents.Count == 0)
            {
                continue;
            }

            // A new dispute has no history yet. For an existing one, the chain continues from its latest record. Two
            // concurrent writers cannot fork the chain: the dispute's version check makes one of them fail and roll back.
            var previousHash = entry.State == EntityState.Added
                ? null
                : await AuditRecords
                    .Where(record => record.EntityId == dispute.Id)
                    .OrderByDescending(record => record.Seq)
                    .Select(record => record.Hash)
                    .FirstOrDefaultAsync(cancellationToken);

            foreach (var disputeEvent in newEvents)
            {
                var data = new Dictionary<string, string>(disputeEvent.Data) { ["eventId"] = disputeEvent.Id.ToString() };
                var record = AuditRecord.Create(
                    disputeEvent.OccurredAt,
                    disputeEvent.ActorType.ToString(),
                    disputeEvent.ActorId,
                    disputeEvent.Type,
                    nameof(Dispute),
                    dispute.Id,
                    data,
                    previousHash);

                AuditRecords.Add(record);
                previousHash = record.Hash;
            }
        }
    }
}
