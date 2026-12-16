using Microsoft.EntityFrameworkCore.Migrations;

namespace DisputePortal.Disputes.Infrastructure.Persistence.Migrations;

/// <summary>
/// Makes "one open dispute per transaction" a rule per client. Core banking ids are only promised unique for one
/// client's accounts, so the old rule could let one client's open dispute block another's and reveal that it exists.
/// The new index is created before the old one is dropped, so the rule holds throughout. While the previous release
/// still runs, two of its submissions racing on one transaction are still refused, but answered with 500 instead of
/// 409, because it looks for the old index's name; a short rollout window accepts that.
/// </summary>
public partial class OpenDisputePerClientTransaction : Migration
{
    private static readonly string[] Columns = ["customer_id", "transaction_id"];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "ux_disputes_open_per_client_transaction",
            schema: "disputes",
            table: "disputes",
            columns: Columns,
            unique: true,
            filter: "status NOT IN ('Withdrawn', 'Closed')");

        migrationBuilder.DropIndex(
            name: "ux_disputes_open_per_transaction",
            schema: "disputes",
            table: "disputes");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Migrations only move forward (ADR-0013).");
}
