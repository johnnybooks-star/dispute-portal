namespace DisputePortal.Notifications.Persistence;

/// <summary>SQL for what EF Core migrations cannot express: the role and its rights, per table.</summary>
internal static class NotificationsSql
{
    /// <summary>
    /// <c>notifications_app</c>, the role the running service uses. It can record what it handled and sent, and move a
    /// dispute's progress forward, but cannot change or delete a record once written, change the schema, or read any
    /// other service's schema. As with the disputes roles, an existing role is built on only if it has no more power
    /// than this gives it.
    /// </summary>
    public const string Roles = """
        DO $$
        BEGIN
            IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'notifications_app') THEN
                CREATE ROLE notifications_app NOLOGIN;
            ELSIF EXISTS (
                SELECT 1 FROM pg_roles
                WHERE rolname = 'notifications_app'
                  AND (rolcanlogin OR rolsuper OR rolcreaterole OR rolcreatedb OR rolbypassrls OR rolreplication)
            ) OR EXISTS (
                SELECT 1 FROM pg_auth_members m JOIN pg_roles r ON r.oid = m.member WHERE r.rolname = 'notifications_app'
            ) THEN
                RAISE EXCEPTION 'Role notifications_app already exists with login, administrative rights or memberships; it must be a plain NOLOGIN role';
            END IF;
        END
        $$;

        GRANT USAGE ON SCHEMA notifications TO notifications_app;
        GRANT SELECT, INSERT ON notifications.processed_messages, notifications.notifications TO notifications_app;
        GRANT SELECT, INSERT ON notifications.dispute_progress TO notifications_app;
        GRANT UPDATE (last_sequence, updated_at) ON notifications.dispute_progress TO notifications_app;
        """;
}
