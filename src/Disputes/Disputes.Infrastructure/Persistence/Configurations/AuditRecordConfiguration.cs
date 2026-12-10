using DisputePortal.BuildingBlocks.Auditing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DisputePortal.Disputes.Infrastructure.Persistence.Configurations;

internal sealed class AuditRecordConfiguration : IEntityTypeConfiguration<AuditRecord>
{
    public void Configure(EntityTypeBuilder<AuditRecord> builder)
    {
        builder.ToTable("audit_records", table => table.HasCheckConstraint("ck_audit_records_position", "position >= 1"));
        builder.HasKey(a => a.Seq);
        builder.Property(a => a.Seq).UseIdentityAlwaysColumn();
        builder.Property(a => a.ActorType).IsRequired();
        builder.Property(a => a.ActorId).IsRequired();
        builder.Property(a => a.Action).IsRequired();
        builder.Property(a => a.EntityType).IsRequired();
        builder.Property(a => a.TraceId).IsRequired();
        builder.Property(a => a.Hash).IsRequired();
        builder.Property(a => a.Data)
            .HasColumnType("jsonb")
            .HasConversion(JsonDictionary.Converter, JsonDictionary.Comparer);

        // The database's own clock at insert time, kept alongside the time the application reports. A large gap
        // between the two is worth investigating. Not part of the hash: it is set by the database, not by us.
        builder.Property<DateTimeOffset>("RecordedAt")
            .HasColumnName("recorded_at")
            .HasDefaultValueSql("clock_timestamp()")
            .ValueGeneratedOnAdd();

        // Each position in an entity's chain can be taken only once, so two writers can never fork a chain. This
        // index also reads one entity's chain in order.
        builder.HasIndex(a => new { a.EntityId, a.Position })
            .HasDatabaseName("ux_audit_records_chain_position")
            .IsUnique();
    }
}
