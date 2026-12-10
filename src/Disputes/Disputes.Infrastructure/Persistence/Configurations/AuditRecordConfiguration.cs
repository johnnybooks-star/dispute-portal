using DisputePortal.BuildingBlocks.Auditing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DisputePortal.Disputes.Infrastructure.Persistence.Configurations;

internal sealed class AuditRecordConfiguration : IEntityTypeConfiguration<AuditRecord>
{
    public void Configure(EntityTypeBuilder<AuditRecord> builder)
    {
        builder.ToTable("audit_records");
        builder.HasKey(a => a.Seq);
        builder.Property(a => a.Seq).UseIdentityAlwaysColumn();
        builder.Property(a => a.ActorType).IsRequired();
        builder.Property(a => a.ActorId).IsRequired();
        builder.Property(a => a.Action).IsRequired();
        builder.Property(a => a.EntityType).IsRequired();
        builder.Property(a => a.Hash).IsRequired();
        builder.Property(a => a.Data)
            .HasColumnType("jsonb")
            .HasConversion(JsonDictionary.Converter, JsonDictionary.Comparer);

        // Reading one entity's chain in order.
        builder.HasIndex(a => new { a.EntityId, a.Seq });
    }
}
