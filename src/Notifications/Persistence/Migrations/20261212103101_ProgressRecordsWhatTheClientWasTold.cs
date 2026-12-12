using Microsoft.EntityFrameworkCore.Migrations;

namespace DisputePortal.Notifications.Persistence.Migrations;

/// <summary>
/// Each dispute's progress also records its latest status and the last event the client was sent a message for, so a
/// late event is sent only while it is still true (ADR-0019).
/// </summary>
public partial class ProgressRecordsWhatTheClientWasTold : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "last_notified_sequence",
            schema: "notifications",
            table: "dispute_progress",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<string>(
            name: "latest_status",
            schema: "notifications",
            table: "dispute_progress",
            type: "character varying(40)",
            maxLength: 40,
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddCheckConstraint(
            name: "ck_dispute_progress_notified",
            schema: "notifications",
            table: "dispute_progress",
            sql: "last_notified_sequence >= 0 AND last_notified_sequence <= last_sequence");

        migrationBuilder.Sql(NotificationsSql.ProgressColumns);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Migrations only move forward (ADR-0013).");
}
