using System;
using DisputePortal.Disputes.Infrastructure.Persistence.Sql;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace DisputePortal.Disputes.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "disputes");

            migrationBuilder.CreateSequence(
                name: "dispute_reference_seq",
                schema: "disputes");

            migrationBuilder.CreateTable(
                name: "audit_records",
                schema: "disputes",
                columns: table => new
                {
                    seq = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    actor_type = table.Column<string>(type: "text", nullable: false),
                    actor_id = table.Column<string>(type: "text", nullable: false),
                    action = table.Column<string>(type: "text", nullable: false),
                    entity_type = table.Column<string>(type: "text", nullable: false),
                    entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    data = table.Column<string>(type: "jsonb", nullable: false),
                    prev_hash = table.Column<byte[]>(type: "bytea", nullable: true),
                    hash = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_audit_records", x => x.seq);
                });

            migrationBuilder.CreateTable(
                name: "disputes",
                schema: "disputes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    reference = table.Column<string>(type: "text", nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<string>(type: "text", nullable: false),
                    transaction_id = table.Column<string>(type: "text", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: false),
                    description = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    outcome = table.Column<string>(type: "text", nullable: true),
                    assigned_agent_id = table.Column<Guid>(type: "uuid", nullable: true),
                    declined_by_agent_id = table.Column<Guid>(type: "uuid", nullable: true),
                    declined_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    client_info_due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    sla_due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    disputed_amount_minor = table.Column<long>(type: "bigint", nullable: false),
                    transaction_snapshot = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_disputes", x => x.id);
                    table.CheckConstraint("ck_disputes_amount_positive", "disputed_amount_minor > 0");
                    table.CheckConstraint("ck_disputes_description_length", "char_length(description) <= 2000");
                });

            migrationBuilder.CreateIndex(
                name: "ix_audit_records_entity_id_seq",
                schema: "disputes",
                table: "audit_records",
                columns: new[] { "entity_id", "seq" });

            migrationBuilder.CreateIndex(
                name: "ix_disputes_queue",
                schema: "disputes",
                table: "disputes",
                column: "sla_due_at",
                filter: "assigned_agent_id IS NULL AND status IN ('Submitted', 'Appealed')");

            migrationBuilder.CreateIndex(
                name: "ix_disputes_reference",
                schema: "disputes",
                table: "disputes",
                column: "reference",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_disputes_sla_open",
                schema: "disputes",
                table: "disputes",
                column: "sla_due_at",
                filter: "status NOT IN ('Declined', 'Withdrawn', 'Closed')");

            migrationBuilder.CreateIndex(
                name: "ux_disputes_open_per_transaction",
                schema: "disputes",
                table: "disputes",
                column: "transaction_id",
                unique: true,
                filter: "status NOT IN ('Declined', 'Withdrawn', 'Closed')");

            // Hand-written SQL for what EF Core migrations cannot express (see InitialSchemaSql for details).
            migrationBuilder.Sql(InitialSchemaSql.CustomerListIndex);
            migrationBuilder.Sql(InitialSchemaSql.DisputeEventsTable);
            migrationBuilder.Sql(InitialSchemaSql.PartitionFunction);
            migrationBuilder.Sql(InitialSchemaSql.AppendOnlyTriggers);
            migrationBuilder.Sql(InitialSchemaSql.ApplicationRole);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(InitialSchemaSql.Down);

            migrationBuilder.DropTable(
                name: "audit_records",
                schema: "disputes");

            migrationBuilder.DropTable(
                name: "disputes",
                schema: "disputes");

            migrationBuilder.DropSequence(
                name: "dispute_reference_seq",
                schema: "disputes");
        }
    }
}
