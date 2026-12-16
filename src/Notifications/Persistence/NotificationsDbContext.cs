using Microsoft.EntityFrameworkCore;

namespace DisputePortal.Notifications.Persistence;

/// <summary>
/// The notifications service's own data, in its own schema. It shares the server with the disputes service but none
/// of its tables: each service owns its schema and reaches the other only through events.
/// </summary>
internal sealed class NotificationsDbContext(DbContextOptions<NotificationsDbContext> options) : DbContext(options)
{
    public const string Schema = "notifications";

    /// <summary>Database role granted to the running service. Created by the first migration.</summary>
    public const string AppRole = "notifications_app";

    public DbSet<ProcessedMessage> ProcessedMessages => Set<ProcessedMessage>();

    public DbSet<DisputeProgress> DisputeProgress => Set<DisputeProgress>();

    public DbSet<Notification> Notifications => Set<Notification>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<ProcessedMessage>(message =>
        {
            message.ToTable("processed_messages", table =>
                table.HasCheckConstraint("ck_processed_messages_outcome", "outcome IN ('Notified', 'NothingToSend', 'Stale')"));
            message.HasKey(m => m.MessageId);
            message.Property(m => m.MessageId).ValueGeneratedNever();
            message.Property(m => m.Outcome).IsRequired();
        });

        modelBuilder.Entity<DisputeProgress>(progress =>
        {
            progress.ToTable("dispute_progress", table =>
            {
                table.HasCheckConstraint("ck_dispute_progress_sequence", "last_sequence > 0");
                table.HasCheckConstraint(
                    "ck_dispute_progress_notified", "last_notified_sequence >= 0 AND last_notified_sequence <= last_sequence");
            });
            progress.HasKey(p => p.DisputeId);
            progress.Property(p => p.DisputeId).ValueGeneratedNever();
            progress.Property(p => p.LatestStatus).HasMaxLength(Messages.DisputeEventRules.MaxStatusLength);

            // Optimistic concurrency on PostgreSQL's row version, in case two consumers ever handle the same dispute
            // during a rebalance: the second save fails and is retried against the new state.
            progress.Property<uint>("Version").IsRowVersion();
        });

        modelBuilder.Entity<Notification>(notification =>
        {
            notification.ToTable("notifications", table =>
            {
                table.HasCheckConstraint("ck_notifications_channel", "channel IN ('Sms', 'Push')");
                // One SMS segment. The templates are written to fit; the database refuses anything longer.
                table.HasCheckConstraint("ck_notifications_body_length", "char_length(body) <= 160");
                table.HasCheckConstraint(
                    "ck_notifications_status", "status IN ('Pending', 'Sent', 'Failed', 'Expired', 'Superseded')");
                table.HasCheckConstraint(
                    "ck_notifications_sent", "(status = 'Sent') = (sent_at IS NOT NULL AND provider_message_id IS NOT NULL)");
                table.HasCheckConstraint("ck_notifications_attempts", "attempts >= 0");
            });
            notification.HasKey(n => n.Id);
            notification.Property(n => n.Id).ValueGeneratedNever();
            notification.Property(n => n.Reference).IsRequired();
            notification.Property(n => n.EventType).IsRequired();
            notification.Property(n => n.Channel).IsRequired();
            notification.Property(n => n.Body).IsRequired();
            notification.HasIndex(n => new { n.MessageId, n.Channel }).IsUnique();
            notification.HasIndex(n => new { n.CustomerId, n.CreatedAt });
            notification.Property(n => n.Status).IsRequired().HasDefaultValue(NotificationStatus.Pending);
            notification.Property(n => n.NextAttemptAt).HasDefaultValueSql("now()");
            notification.Property(n => n.LastError).HasMaxLength(64);
            notification.Property(n => n.ProviderMessageId).HasMaxLength(128);

            // The sender's queue: only messages still waiting, in the order they become due.
            notification.HasIndex(n => n.NextAttemptAt).HasFilter("status = 'Pending'").HasDatabaseName("ix_notifications_due");

            // Finding a newer message about the same dispute on the same channel, to replace an older one not yet sent.
            notification.HasIndex(n => new { n.Reference, n.Channel, n.CreatedAt });
        });
    }
}
