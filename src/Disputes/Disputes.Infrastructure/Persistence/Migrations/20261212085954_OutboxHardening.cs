using DisputePortal.Disputes.Infrastructure.Persistence.Sql;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DisputePortal.Disputes.Infrastructure.Persistence.Migrations;

/// <summary>
/// Tightens the outbox after a review (see <see cref="OutboxSql.Hardening"/>): only the dispute event topic can be
/// queued, sent messages are removed only through a guarded function, and no system role may inherit rights through
/// membership of another. Safe while the previous release runs: it only ever queued that topic.
/// </summary>
public partial class OutboxHardening : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(OutboxSql.RoleMembershipCheck);
        migrationBuilder.Sql(OutboxSql.Hardening);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Migrations only move forward (ADR-0013).");
}
