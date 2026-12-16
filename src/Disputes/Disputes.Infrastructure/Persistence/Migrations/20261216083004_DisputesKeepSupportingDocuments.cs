using DisputePortal.Disputes.Infrastructure.Persistence.Sql;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DisputePortal.Disputes.Infrastructure.Persistence.Migrations;

/// <summary>
/// The record of each supporting document a client adds: where it is stored, what it really is, its size and SHA-256,
/// and whether it was scanned (ADR-0030). Append-only like the timeline: the application may add a record and never
/// change or remove one, and a dispute with documents cannot be deleted.
/// </summary>
public partial class DisputesKeepSupportingDocuments : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "evidence",
            schema: "disputes",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                dispute_id = table.Column<Guid>(type: "uuid", nullable: false),
                object_key = table.Column<string>(type: "text", nullable: false),
                file_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                content_type = table.Column<string>(type: "text", nullable: false),
                size_bytes = table.Column<long>(type: "bigint", nullable: false),
                sha256 = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                scan = table.Column<string>(type: "text", nullable: false),
                added_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_evidence", x => x.id);
                table.CheckConstraint("ck_evidence_content_type", "content_type IN ('application/pdf', 'image/jpeg', 'image/png')");
                table.CheckConstraint("ck_evidence_file_name", "char_length(file_name) BETWEEN 1 AND 100");
                table.CheckConstraint("ck_evidence_object_key", "object_key = 'evidence/' || replace(dispute_id::text, '-', '') || '/' || replace(id::text, '-', '')");
                table.CheckConstraint("ck_evidence_scan", "scan IN ('Clean', 'NotScanned')");
                table.CheckConstraint("ck_evidence_sha256", "sha256 ~ '^[0-9a-f]{64}$'");
                table.CheckConstraint("ck_evidence_size", "size_bytes > 0 AND size_bytes <= 5242880");
                table.ForeignKey(
                    name: "fk_evidence_disputes_dispute_id",
                    column: x => x.dispute_id,
                    principalSchema: "disputes",
                    principalTable: "disputes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "ix_evidence_dispute_id",
            schema: "disputes",
            table: "evidence",
            column: "dispute_id");

        migrationBuilder.CreateIndex(
            name: "ix_evidence_object_key",
            schema: "disputes",
            table: "evidence",
            column: "object_key",
            unique: true);

        migrationBuilder.Sql(EvidenceSql.AppendOnly);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Migrations only move forward (ADR-0013).");
}
