using DisputePortal.Notifications.Persistence;
using Npgsql;

namespace DisputePortal.Notifications.Tests;

/// <summary>
/// What the service's own role can and cannot do. What it recorded, it cannot change or delete; it can only move a
/// dispute's progress forward; and it cannot change the schema.
/// </summary>
public sealed class NotificationsPermissionTests(NotificationsDatabase database)
{
    [Theory]
    [InlineData("UPDATE notifications.notifications SET body = 'changed'")]
    [InlineData("DELETE FROM notifications.notifications")]
    [InlineData("UPDATE notifications.processed_messages SET outcome = 'Notified'")]
    [InlineData("DELETE FROM notifications.processed_messages")]
    [InlineData("DELETE FROM notifications.dispute_progress")]
    [InlineData("UPDATE notifications.dispute_progress SET dispute_id = gen_random_uuid()")]
    [InlineData("TRUNCATE notifications.notifications")]
    [InlineData("CREATE TABLE notifications.shadow (id int)")]
    public async Task The_service_cannot_rewrite_what_it_recorded_or_change_the_schema(string sql) =>
        (await Should.ThrowAsync<PostgresException>(() => database.ExecuteAsync(sql))).SqlState
            .ShouldBe(PostgresErrorCodes.InsufficientPrivilege);

    [Fact]
    public async Task A_message_longer_than_one_sms_is_refused_by_the_database()
    {
        var refused = await Should.ThrowAsync<PostgresException>(() => database.ExecuteAsync(
            $"""
            INSERT INTO notifications.notifications (id, message_id, customer_id, reference, event_type, channel, body, created_at)
            VALUES (gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), 'DSP-1', 'DisputeSubmitted', 'Sms', '{new string('x', 161)}', now())
            """));

        refused.ConstraintName.ShouldBe("ck_notifications_body_length");
    }

    [Fact]
    public async Task A_role_that_already_exists_with_more_power_than_it_should_stops_the_migration()
    {
        await database.ExecuteAsync($"ALTER ROLE {NotificationsDbContext.AppRole} LOGIN", asOwner: true);
        try
        {
            (await Should.ThrowAsync<PostgresException>(() => database.ExecuteAsync(NotificationsSql.Roles, asOwner: true)))
                .MessageText.ShouldContain(NotificationsDbContext.AppRole);
        }
        finally
        {
            await database.ExecuteAsync($"ALTER ROLE {NotificationsDbContext.AppRole} NOLOGIN", asOwner: true);
        }
    }

    [Fact]
    public void The_migration_cannot_be_rolled_back() =>
        Should.Throw<NotSupportedException>(() => new Persistence.Migrations.InitialNotifications().DownOperations);
}
