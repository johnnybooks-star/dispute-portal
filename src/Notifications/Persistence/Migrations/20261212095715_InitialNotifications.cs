using DisputePortal.Notifications.Persistence;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DisputePortal.Notifications.Persistence.Migrations;

/// <summary>
/// The notifications schema: the record of handled events, each dispute's progress, the client's messages, and the
/// least-privilege role the running service uses.
/// </summary>
public partial class InitialNotifications : Migration
{
    private static readonly string[] CustomerTimeColumns = ["customer_id", "created_at"];
    private static readonly string[] MessageChannelColumns = ["message_id", "channel"];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "notifications");

        migrationBuilder.CreateTable(
            name: "dispute_progress",
            schema: "notifications",
            columns: table => new
            {
                dispute_id = table.Column<Guid>(type: "uuid", nullable: false),
                last_sequence = table.Column<int>(type: "integer", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_dispute_progress", x => x.dispute_id);
                table.CheckConstraint("ck_dispute_progress_sequence", "last_sequence > 0");
            });

        migrationBuilder.CreateTable(
            name: "notifications",
            schema: "notifications",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                message_id = table.Column<Guid>(type: "uuid", nullable: false),
                customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                reference = table.Column<string>(type: "text", nullable: false),
                event_type = table.Column<string>(type: "text", nullable: false),
                channel = table.Column<string>(type: "text", nullable: false),
                body = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_notifications", x => x.id);
                table.CheckConstraint("ck_notifications_body_length", "char_length(body) <= 160");
                table.CheckConstraint("ck_notifications_channel", "channel IN ('Sms', 'Push')");
            });

        migrationBuilder.CreateTable(
            name: "processed_messages",
            schema: "notifications",
            columns: table => new
            {
                message_id = table.Column<Guid>(type: "uuid", nullable: false),
                dispute_id = table.Column<Guid>(type: "uuid", nullable: false),
                sequence = table.Column<int>(type: "integer", nullable: false),
                outcome = table.Column<string>(type: "text", nullable: false),
                processed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_processed_messages", x => x.message_id);
                table.CheckConstraint("ck_processed_messages_outcome", "outcome IN ('Notified', 'NothingToSend', 'Stale')");
            });

        migrationBuilder.CreateIndex(
            name: "ix_notifications_customer_id_created_at",
            schema: "notifications",
            table: "notifications",
            columns: CustomerTimeColumns);

        migrationBuilder.CreateIndex(
            name: "ix_notifications_message_id_channel",
            schema: "notifications",
            table: "notifications",
            columns: MessageChannelColumns,
            unique: true);

        // The role and its rights, per table, which EF Core migrations cannot express.
        migrationBuilder.Sql(NotificationsSql.Roles);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Migrations only move forward (ADR-0013).");
}
