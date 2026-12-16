using DisputePortal.Notifications.Persistence;
using Microsoft.Extensions.DependencyInjection;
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
    [InlineData("UPDATE notifications.notifications SET customer_id = gen_random_uuid()")]
    [InlineData("UPDATE notifications.notifications SET channel = 'Push'")]
    [InlineData("UPDATE notifications.notifications SET created_at = now()")]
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
    public async Task The_service_can_move_a_message_s_delivery_and_nothing_else() =>
        await database.ExecuteAsync("""
            UPDATE notifications.notifications
            SET status = 'Pending', attempts = attempts, next_attempt_at = now(), last_error = NULL
            WHERE false
            """);

    [Fact]
    public async Task A_message_marked_sent_without_the_provider_s_id_is_refused_by_the_database()
    {
        var refused = await Should.ThrowAsync<PostgresException>(() => database.ExecuteAsync(
            """
            INSERT INTO notifications.notifications (id, message_id, customer_id, reference, event_type, channel, body, created_at, status)
            VALUES (gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), 'DSP-1', 'DisputeSubmitted', 'Sms', 'Hello', now(), 'Sent')
            """));

        refused.ConstraintName.ShouldBe("ck_notifications_sent");
    }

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

    [Theory]
    [InlineData("CREATE TABLE public.left_behind (id int); GRANT SELECT ON public.left_behind TO notifications_app", "DROP TABLE public.left_behind")]
    [InlineData("ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT SELECT ON TABLES TO notifications_app", "ALTER DEFAULT PRIVILEGES IN SCHEMA public REVOKE SELECT ON TABLES FROM notifications_app")]
    [InlineData("DO $$ BEGIN EXECUTE format('GRANT CREATE ON DATABASE %I TO notifications_app', current_database()); END $$", "DO $$ BEGIN EXECUTE format('REVOKE CREATE ON DATABASE %I FROM notifications_app', current_database()); END $$")]
    public async Task A_role_that_was_already_granted_something_elsewhere_stops_the_migration(string grant, string undo)
    {
        // A role left behind with rights on another schema, a default privilege or the right to create schemas would
        // keep them after the migration builds on it.
        await database.ExecuteAsync(grant, asOwner: true);
        try
        {
            (await Should.ThrowAsync<PostgresException>(() => database.ExecuteAsync(NotificationsSql.Roles, asOwner: true)))
                .MessageText.ShouldContain(NotificationsDbContext.AppRole);
        }
        finally
        {
            await database.ExecuteAsync(undo, asOwner: true);
        }
    }

    [Fact]
    public async Task The_role_script_accepts_the_role_it_built_itself() =>
        await database.ExecuteAsync(NotificationsSql.Roles, asOwner: true);

    [Fact]
    public async Task Several_migrators_started_together_on_a_new_database_all_finish_and_apply_everything_once()
    {
        // A retried deployment can start a migration job while the last one is still running.
        var (connectionString, drop) = await database.CreateScratchDatabaseAsync();
        await using var _ = drop;

        await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            await using var services = new ServiceCollection()
                .AddLogging()
                .AddNotificationsPersistence(connectionString)
                .BuildServiceProvider();
            await services.MigrateNotificationsDatabaseAsync(TestContext.Current.CancellationToken);
        }));

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var count = new NpgsqlCommand("SELECT count(*) FROM notifications.ef_migrations_history", connection);
        ((long)(await count.ExecuteScalarAsync(TestContext.Current.CancellationToken))!).ShouldBe(MigrationCount);
    }

    private static int MigrationCount => typeof(NotificationsDbContext).Assembly.GetTypes()
        .Count(type => type.IsSubclassOf(typeof(Microsoft.EntityFrameworkCore.Migrations.Migration)));

    [Fact]
    public void No_migration_can_be_rolled_back()
    {
        var migrations = typeof(NotificationsDbContext).Assembly.GetTypes()
            .Where(type => type.IsSubclassOf(typeof(Microsoft.EntityFrameworkCore.Migrations.Migration)))
            .ToList();

        migrations.Count.ShouldBeGreaterThanOrEqualTo(2);
        migrations.ShouldAllBe(type => Throws(() => ((Microsoft.EntityFrameworkCore.Migrations.Migration)Activator.CreateInstance(type)!).DownOperations));
    }

    [Fact]
    public async Task The_service_can_move_only_the_progress_columns()
    {
        await database.ExecuteAsync(
            "UPDATE notifications.dispute_progress SET last_sequence = last_sequence, latest_status = latest_status, " +
            "last_notified_sequence = last_notified_sequence, updated_at = updated_at");
    }

    private static bool Throws(Func<object> action)
    {
        try
        {
            action();
            return false;
        }
        catch (NotSupportedException)
        {
            return true;
        }
    }
}
