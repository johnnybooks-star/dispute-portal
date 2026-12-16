using Microsoft.EntityFrameworkCore.Migrations;

namespace DisputePortal.Notifications.Persistence.Migrations;

/// <summary>
/// The notifications table becomes this service's outbox: each message now records whether it was sent, how often
/// sending failed and when to try again (ADR-0029). The service's role may move those columns only. Messages written
/// before this start as Pending, since none was actually sent; any older than a day expire rather than go out late.
/// </summary>
public partial class NotificationsAreSentFromAnOutbox : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "attempts",
            schema: "notifications",
            table: "notifications",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<string>(
            name: "last_error",
            schema: "notifications",
            table: "notifications",
            type: "character varying(64)",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "next_attempt_at",
            schema: "notifications",
            table: "notifications",
            type: "timestamp with time zone",
            nullable: false,
            defaultValueSql: "now()");

        migrationBuilder.AddColumn<string>(
            name: "provider_message_id",
            schema: "notifications",
            table: "notifications",
            type: "character varying(128)",
            maxLength: 128,
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "sent_at",
            schema: "notifications",
            table: "notifications",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "status",
            schema: "notifications",
            table: "notifications",
            type: "text",
            nullable: false,
            defaultValue: "Pending");

        migrationBuilder.CreateIndex(
            name: "ix_notifications_due",
            schema: "notifications",
            table: "notifications",
            column: "next_attempt_at",
            filter: "status = 'Pending'");

        migrationBuilder.CreateIndex(
            name: "ix_notifications_reference_channel_created_at",
            schema: "notifications",
            table: "notifications",
            columns: ["reference", "channel", "created_at"]);

        migrationBuilder.AddCheckConstraint(
            name: "ck_notifications_attempts",
            schema: "notifications",
            table: "notifications",
            sql: "attempts >= 0");

        migrationBuilder.AddCheckConstraint(
            name: "ck_notifications_sent",
            schema: "notifications",
            table: "notifications",
            sql: "(status = 'Sent') = (sent_at IS NOT NULL AND provider_message_id IS NOT NULL)");

        migrationBuilder.AddCheckConstraint(
            name: "ck_notifications_status",
            schema: "notifications",
            table: "notifications",
            sql: "status IN ('Pending', 'Sent', 'Failed', 'Expired', 'Superseded')");

        migrationBuilder.Sql(NotificationsSql.DeliveryColumns);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Migrations only move forward (ADR-0013).");
}
