using DisputePortal.Disputes.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DisputePortal.Disputes.Infrastructure.Persistence.Configurations;

internal sealed class DisputeEventConfiguration : IEntityTypeConfiguration<DisputeEvent>
{
    public void Configure(EntityTypeBuilder<DisputeEvent> builder)
    {
        // The table is partitioned by month, which EF Core migrations cannot express, so the migration creates it in
        // SQL. EF Core still maps it for reading and writing.
        builder.ToTable("dispute_events", table => table.ExcludeFromMigrations());

        // A partitioned table's primary key must include the partition column.
        builder.HasKey(e => new { e.Id, e.OccurredAt });
        builder.Property(e => e.Type).IsRequired();
        builder.Property(e => e.ActorType).HasConversion<string>();
        builder.Property(e => e.ActorId).IsRequired();
        builder.Property(e => e.Channel).HasConversion<string>();
        builder.Property(e => e.Sequence);
        builder.Property(e => e.Data)
            .HasColumnType("jsonb")
            .HasConversion(JsonDictionary.Converter, JsonDictionary.Comparer);
    }
}
