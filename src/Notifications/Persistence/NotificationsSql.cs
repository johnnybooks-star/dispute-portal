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
            ELSIF EXISTS (
                -- Anything it owns, or any right it holds, in this database other than on the notifications schema and
                -- its own objects: those it would keep, unseen, after this script builds on it.
                SELECT 1
                FROM pg_shdepend d
                JOIN pg_database db ON db.oid = d.dbid AND db.datname = current_database()
                WHERE d.refclassid = 'pg_authid'::regclass
                  AND d.refobjid = 'notifications_app'::regrole
                  AND d.deptype IN ('o', 'a', 'd', 'i')
                  AND NOT (d.classid = 'pg_namespace'::regclass AND d.objid = 'notifications'::regnamespace)
                  AND NOT (d.classid = 'pg_class'::regclass
                           AND d.objid IN (SELECT oid FROM pg_class WHERE relnamespace = 'notifications'::regnamespace))
            ) OR EXISTS (
                -- Rights on the database itself are recorded with the server, not with this database.
                SELECT 1 FROM pg_database db, aclexplode(db.datacl) a
                WHERE db.datname = current_database()
                  AND a.grantee = 'notifications_app'::regrole
                  AND a.privilege_type = 'CREATE'
            ) THEN
                RAISE EXCEPTION 'Role notifications_app already owns objects or holds rights outside the notifications schema; revoke them first';
            END IF;
        END
        $$;

        GRANT USAGE ON SCHEMA notifications TO notifications_app;
        GRANT SELECT, INSERT ON notifications.processed_messages, notifications.notifications TO notifications_app;
        GRANT SELECT, INSERT ON notifications.dispute_progress TO notifications_app;
        GRANT UPDATE (last_sequence, updated_at) ON notifications.dispute_progress TO notifications_app;
        """;

    /// <summary>
    /// The sender moves a notification's delivery columns, and nothing else: who a message is for and what it says are
    /// fixed when it is written.
    /// </summary>
    public const string DeliveryColumns = """
        GRANT UPDATE (status, attempts, next_attempt_at, sent_at, provider_message_id, last_error)
            ON notifications.notifications TO notifications_app;
        """;

    /// <summary>The service may also move the two columns that decide whether a late message is still true.</summary>
    public const string ProgressColumns = """
        GRANT UPDATE (latest_status, last_notified_sequence) ON notifications.dispute_progress TO notifications_app;
        """;
}
