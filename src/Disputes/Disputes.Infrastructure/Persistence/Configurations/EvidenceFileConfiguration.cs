using DisputePortal.Disputes.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DisputePortal.Disputes.Infrastructure.Persistence.Configurations;

internal sealed class EvidenceFileConfiguration : IEntityTypeConfiguration<EvidenceFile>
{
    public void Configure(EntityTypeBuilder<EvidenceFile> builder)
    {
        // A document's record never changes after it is written: the migration adds triggers that refuse updates,
        // deletes and truncation, and the application's role may only read and insert.
        builder.ToTable("evidence", table =>
        {
            table.HasCheckConstraint("ck_evidence_size", $"size_bytes > 0 AND size_bytes <= {EvidenceRules.MaxSizeBytes}");
            table.HasCheckConstraint("ck_evidence_content_type",
                $"content_type IN ({string.Join(", ", EvidenceRules.AllowedContentTypes.Keys.Select(type => $"'{type}'"))})");
            table.HasCheckConstraint("ck_evidence_sha256", "sha256 ~ '^[0-9a-f]{64}$'");
            table.HasCheckConstraint("ck_evidence_file_name", $"char_length(file_name) BETWEEN 1 AND {EvidenceRules.MaxFileNameLength}");

            // The key is built from the two ids and nothing else, so no value the client sent can ever be part of it.
            table.HasCheckConstraint("ck_evidence_object_key",
                "object_key = 'evidence/' || replace(dispute_id::text, '-', '') || '/' || replace(id::text, '-', '')");
            table.HasCheckConstraint("ck_evidence_scan", "scan IN ('Clean', 'NotScanned')");
        });

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.ObjectKey).IsRequired();
        builder.HasIndex(e => e.ObjectKey).IsUnique();
        builder.Property(e => e.FileName).IsRequired().HasMaxLength(EvidenceRules.MaxFileNameLength);
        builder.Property(e => e.ContentType).IsRequired();
        builder.Property(e => e.Sha256).IsRequired().HasMaxLength(64).IsFixedLength();
        builder.Property(e => e.Scan).HasConversion<string>();
        builder.HasIndex(e => e.DisputeId);
    }
}
