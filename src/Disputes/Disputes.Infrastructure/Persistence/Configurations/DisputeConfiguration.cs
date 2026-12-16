using DisputePortal.Disputes.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DisputePortal.Disputes.Infrastructure.Persistence.Configurations;

internal sealed class DisputeConfiguration : IEntityTypeConfiguration<Dispute>
{
    public void Configure(EntityTypeBuilder<Dispute> builder)
    {
        // The database checks the rules a row must always satisfy, so even a direct SQL update by the application's
        // role cannot store a state the domain could never produce.
        builder.ToTable("disputes", table =>
        {
            table.HasCheckConstraint("ck_disputes_description_length", $"char_length(description) <= {Dispute.MaxDescriptionLength}");
            table.HasCheckConstraint("ck_disputes_amount_positive", "disputed_amount_minor > 0");
            table.HasCheckConstraint("ck_disputes_currency", "currency ~ '^[A-Z]{3}$'");
            table.HasCheckConstraint("ck_disputes_version", "version >= 0");
            table.HasCheckConstraint("ck_disputes_status", $"status IN ({SqlList<DisputeStatus>()})");
            table.HasCheckConstraint("ck_disputes_reason", $"reason IN ({SqlList<DisputeReason>()})");
            table.HasCheckConstraint("ck_disputes_outcome", $"outcome IS NULL OR outcome IN ({SqlList<DisputeOutcome>()})");

            // Four eyes: whoever approves or rejects a credit is never the agent who asked for it, and a dispute can
            // only wait for approval once someone has asked.
            table.HasCheckConstraint("ck_disputes_four_eyes",
                "approval_decided_by IS NULL OR (approval_requested_by IS NOT NULL AND approval_decided_by <> approval_requested_by)");
            table.HasCheckConstraint("ck_disputes_pending_approval_has_requester",
                "status <> 'PendingApproval' OR approval_requested_by IS NOT NULL");

            // The appeal window is counted from the decline, so a declined dispute must say when that was.
            table.HasCheckConstraint("ck_disputes_declined_has_date", "status <> 'Declined' OR declined_at IS NOT NULL");
            table.HasCheckConstraint("ck_disputes_timeline_length", "timeline_length > 0");

            // A submission key always comes with the fingerprint of its request, in the shapes SubmissionKey accepts.
            table.HasCheckConstraint("ck_disputes_idempotency_key",
                "(idempotency_key IS NULL AND request_fingerprint IS NULL) OR " +
                "(idempotency_key ~ '^[A-Za-z0-9_-]{16,64}$' AND request_fingerprint ~ '^[0-9a-f]{64}$')");

            // Priority is stored as a number so the queue can sort on it. Hardship always means high priority.
            var priorities = string.Join(", ", Enum.GetValues<DisputePriority>().Select(p => (short)p));
            table.HasCheckConstraint("ck_disputes_priority", $"priority IN ({priorities})");
            table.HasCheckConstraint("ck_disputes_hardship_is_priority",
                $"hardship_declared_at IS NULL OR priority = {(short)DisputePriority.High}");
        });

        builder.HasKey(d => d.Id);
        builder.Property(d => d.Reference).IsRequired();
        builder.HasIndex(d => d.Reference).IsUnique();

        // Enums are stored as text so the data stays readable in SQL and survives reordering of the enum.
        builder.Property(d => d.Reason).HasConversion<string>();
        builder.Property(d => d.Status).HasConversion<string>();
        builder.Property(d => d.Outcome).HasConversion<string>();
        builder.Property(d => d.Priority).HasConversion<short>();
        builder.Property(d => d.Description).IsRequired();
        builder.Property(d => d.AccountId).IsRequired();
        builder.Property(d => d.TransactionId).IsRequired();

        builder.ComplexProperty(d => d.DisputedAmount, money =>
        {
            money.Property(m => m.Minor).HasColumnName("disputed_amount_minor");
            money.Property(m => m.Currency).HasColumnName("currency").HasMaxLength(3).IsFixedLength();
        });

        // The transaction as the client saw it at lodgement, kept as a JSON document.
        builder.ComplexProperty(d => d.Transaction, transaction =>
        {
            transaction.ToJson("transaction_snapshot");
            transaction.Property(t => t.Direction).HasConversion<string>();
            transaction.Property(t => t.Channel).HasConversion<string>();
            transaction.Property(t => t.Status).HasConversion<string>();
            transaction.ComplexProperty(t => t.Amount, amount =>
            {
                amount.Property(m => m.Minor);
                amount.Property(m => m.Currency);
            });
        });

        // Optimistic concurrency: updates include "WHERE version = <value read>", so a stale write fails instead of
        // silently overwriting someone else's change.
        builder.Property(d => d.Version).IsConcurrencyToken();

        builder.HasMany(d => d.Events)
            .WithOne()
            .HasForeignKey(e => e.DisputeId);
        builder.Navigation(d => d.Events).HasField("_events").UsePropertyAccessMode(PropertyAccessMode.Field);

        // Documents outlive any attempt to remove their dispute: the database refuses the delete instead of cascading.
        builder.HasMany(d => d.Evidence)
            .WithOne()
            .HasForeignKey(e => e.DisputeId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(d => d.Evidence).HasField("_evidence").UsePropertyAccessMode(PropertyAccessMode.Field);

        // One open dispute per transaction, enforced by the database. Two simultaneous submissions cannot both win:
        // the second fails with a unique violation that the API turns into 409 Conflict.
        var inactive = string.Join(", ", DisputeTransitions.InactiveStatuses.Select(status => $"'{status}'"));
        // Per client and transaction: core banking ids are only promised unique for one client's accounts, so a global
        // rule could let one client's open dispute block another's and reveal that it exists.
        builder.HasIndex(d => new { d.CustomerId, d.TransactionId })
            .HasDatabaseName("ux_disputes_open_per_client_transaction")
            .IsUnique()
            .HasFilter($"status NOT IN ({inactive})");

        // One dispute per client per Idempotency-Key. Two retries racing each other cannot both create a dispute; the
        // loser fails here and is given the winner's dispute. Keys belong to the client, so two clients may pick the
        // same one. The application's role cannot update either column, so a key cannot be moved to another dispute.
        builder.Property(d => d.IdempotencyKey).HasMaxLength(64);
        builder.Property(d => d.RequestFingerprint).HasMaxLength(64).IsFixedLength();
        builder.HasIndex(d => new { d.CustomerId, d.IdempotencyKey })
            .HasDatabaseName("ux_disputes_idempotency_key")
            .IsUnique()
            .HasFilter("idempotency_key IS NOT NULL");

        // The agent queue: unassigned work, clients in hardship first, then the earliest resolution date.
        builder.HasIndex(d => new { d.Priority, d.SlaDueAt }, "Queue")
            .HasDatabaseName("ix_disputes_queue")
            .IsDescending(true, false)
            .HasFilter("assigned_agent_id IS NULL AND status IN ('Submitted', 'Appealed')");

        // The SLA sweeper: open disputes by deadline.
        builder.HasIndex(d => d.SlaDueAt, "SlaSweeper")
            .HasDatabaseName("ix_disputes_sla_open")
            .HasFilter($"status NOT IN ({inactive})");

        // The covering index for the client's dispute lists is created in SQL in the migration, because it includes
        // a column of the money value object.
    }

    /// <summary>The enum's names as a quoted SQL list, for example 'Submitted', 'InReview'.</summary>
    private static string SqlList<TEnum>()
        where TEnum : struct, Enum =>
        string.Join(", ", Enum.GetNames<TEnum>().Select(name => $"'{name}'"));
}
