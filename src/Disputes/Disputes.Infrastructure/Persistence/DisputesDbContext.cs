using System.Diagnostics;
using DisputePortal.BuildingBlocks.Auditing;
using DisputePortal.Disputes.Domain;
using DisputePortal.Disputes.Infrastructure.Persistence.Outbox;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DisputePortal.Disputes.Infrastructure.Persistence;

/// <summary>
/// The disputes database. Saving changes also writes the audit trail and the outbox: every new timeline event gets an
/// audit record, chained to the dispute's previous record, and a message for Kafka, all in the same transaction.
/// </summary>
/// <remarks>
/// Changes made through tracked entities are always audited. Set-based updates (ExecuteUpdate, ExecuteDelete) and raw
/// SQL would bypass that, so an architecture test bans them in the source code, and the timeline and audit sets are
/// internal to this assembly.
/// </remarks>
public sealed class DisputesDbContext(DbContextOptions<DisputesDbContext> options, AuditFingerprint fingerprint)
    : DbContext(options)
{
    /// <summary>The module's PostgreSQL schema. Keeps its tables separate from other modules sharing a database.</summary>
    public const string Schema = "disputes";

    /// <summary>Database role granted to the running application. Created by the first migration.</summary>
    public const string AppRole = "disputes_app";

    /// <summary>Database role allowed to run partition maintenance. Created by the first migration.</summary>
    public const string MaintenanceRole = "disputes_maintenance";

    /// <summary>Database role of the outbox relay: reads the outbox and records delivery, nothing else.</summary>
    public const string RelayRole = "disputes_relay";

    public DbSet<Dispute> Disputes => Set<Dispute>();

    internal DbSet<DisputeEvent> DisputeEvents => Set<DisputeEvent>();

    internal DbSet<AuditRecord> AuditRecords => Set<AuditRecord>();

    internal DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        try
        {
            await AddAuditRecordsAsync(cancellationToken);
            AddOutboxMessages();
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }
        catch (DbUpdateException exception) when (exception is not DbUpdateConcurrencyException && IsLostRace(exception))
        {
            // Two writers loaded the same version of a dispute and both added its next event. Whichever check
            // PostgreSQL runs first, the version, the audit chain position or the outbox order, it is the same
            // conflict, so callers always see it as one: someone else changed the dispute first.
            ForgetPreparedRecords();
            throw new DbUpdateConcurrencyException("Another change to this dispute was saved first.", exception);
        }
        catch
        {
            ForgetPreparedRecords();
            throw;
        }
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
            // concurrent writers cannot fork the chain: the dispute's version check makes one of them fail, and the
            // database allows each position in a chain only once.
            var latest = entry.State == EntityState.Added
                ? null
                : await AuditRecords
                    .Where(record => record.EntityId == dispute.Id)
                    .OrderByDescending(record => record.Position)
                    .Select(record => new { record.Position, record.Hash })
                    .FirstOrDefaultAsync(cancellationToken);

            var position = latest?.Position ?? 0;
            var previousHash = latest?.Hash;
            var traceId = Activity.Current is { } activity ? activity.TraceId.ToHexString() : string.Empty;

            foreach (var disputeEvent in newEvents)
            {
                var record = AuditRecord.Create(
                    new AuditEntry(
                        disputeEvent.OccurredAt,
                        disputeEvent.ActorType.ToString(),
                        disputeEvent.ActorId,
                        disputeEvent.Type,
                        nameof(Dispute),
                        dispute.Id,
                        AuditData(disputeEvent),
                        traceId),
                    ++position,
                    previousHash);

                AuditRecords.Add(record);
                previousHash = record.Hash;
            }
        }
    }

    /// <summary>
    /// Nothing was written. Forgets every audit record and message prepared for this attempt, including any prepared
    /// before a failure part-way through, so a retry (after the caller has reloaded the dispute) builds the chain again
    /// from what the database actually holds, and no event is audited or queued twice.
    /// </summary>
    private void ForgetPreparedRecords()
    {
        foreach (var entry in ChangeTracker.Entries()
            .Where(e => e.State == EntityState.Added && e.Entity is AuditRecord or OutboxMessage)
            .ToList())
        {
            entry.State = EntityState.Detached;
        }
    }

    private static bool IsLostRace(DbUpdateException exception) =>
        exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: "ux_outbox_messages_key_sequence" or "ux_audit_records_chain_position",
        };

    /// <summary>
    /// Queues one message per new timeline event, each with its place in the dispute's order. Each describes the
    /// dispute as this save leaves it, so a consumer never sees a status the database did not hold.
    /// </summary>
    private void AddOutboxMessages()
    {
        foreach (var entry in ChangeTracker.Entries<Dispute>().Where(e => e.State is EntityState.Added or EntityState.Modified).ToList())
        {
            foreach (var disputeEvent in entry.Entity.Events.Where(e => Entry(e).State == EntityState.Added))
            {
                OutboxMessages.Add(OutboxMessage.For(entry.Entity, disputeEvent));
            }
        }
    }

    /// <summary>
    /// The event's data for the permanent audit trail. Free text a person wrote is replaced by a keyed fingerprint (see
    /// <see cref="AuditFingerprint"/>): the audit trail still proves exactly what was said, without keeping personal
    /// information in a table that can never be changed.
    /// </summary>
    private Dictionary<string, string> AuditData(DisputeEvent disputeEvent)
    {
        var data = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in disputeEvent.Data)
        {
            data[key] = DisputeEvent.FreeTextKeys.Contains(key) ? fingerprint.Of(disputeEvent.Id, value) : value;
        }

        data["eventId"] = disputeEvent.Id.ToString();
        data["channel"] = disputeEvent.Channel.ToString();
        return data;
    }
}
