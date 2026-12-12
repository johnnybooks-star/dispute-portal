using DisputePortal.Disputes.Infrastructure.Persistence.Sql;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DisputePortal.Disputes.Infrastructure.Persistence.Migrations;

/// <summary>
/// Stores the outbox payload as <c>json</c>, which keeps the text exactly as written, instead of <c>jsonb</c>, which
/// reordered and reformatted it (see <see cref="OutboxSql.PayloadAsWritten"/>). Rewrites the outbox table, which holds
/// at most a few days of messages.
/// </summary>
public partial class OutboxPayloadAsWritten : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql(OutboxSql.PayloadAsWritten);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Migrations only move forward (ADR-0013).");
}
