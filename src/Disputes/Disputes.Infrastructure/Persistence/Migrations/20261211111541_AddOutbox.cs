using DisputePortal.Disputes.Infrastructure.Persistence.Sql;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DisputePortal.Disputes.Infrastructure.Persistence.Migrations;

/// <summary>
/// The outbox of events for Kafka (ADR-0005) and the relay's role. Additive only: nothing existing changes, so it is
/// safe to apply while the previous release is still running.
/// </summary>
public partial class AddOutbox : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(OutboxSql.Table);
        migrationBuilder.Sql(OutboxSql.Roles);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("The outbox may hold events not yet sent and cannot be rolled back.");
}
