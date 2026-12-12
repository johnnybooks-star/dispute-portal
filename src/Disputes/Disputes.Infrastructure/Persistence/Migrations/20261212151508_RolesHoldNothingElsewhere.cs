using DisputePortal.Disputes.Infrastructure.Persistence.Sql;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DisputePortal.Disputes.Infrastructure.Persistence.Migrations;

/// <summary>
/// Refuses to go on if a system role owns or holds anything outside the disputes schema (see
/// <see cref="RoleSql.NothingElsewhere"/>). Changes nothing, so it is safe while the previous release runs.
/// </summary>
public partial class RolesHoldNothingElsewhere : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(RoleSql.NothingElsewhere);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Migrations only move forward (ADR-0013).");
}
