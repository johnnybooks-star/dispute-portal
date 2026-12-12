namespace DisputePortal.Disputes.Infrastructure.Persistence.Sql;

/// <summary>Checks on the system's group roles that apply across every migration.</summary>
internal static class RoleSql
{
    /// <summary>
    /// Refuses to go on if any of the system's group roles owns anything, or holds any right, in this database outside
    /// the <c>disputes</c> schema and its objects, including default privileges and the right to create schemas.
    /// </summary>
    /// <remarks>
    /// Roles are shared by every database on the server, so one may already exist when the migrations first run. The
    /// earlier checks cover its attributes (login, superuser and the like) and its memberships, but not rights granted
    /// to it directly: a pre-existing <c>disputes_relay</c> with SELECT on another schema's tables would keep that
    /// access, unseen. Every right the migrations give is on the disputes schema or something in it, so anything else
    /// was granted by someone else. Rights in other databases on the server are that database's business.
    /// </remarks>
    public const string NothingElsewhere = """
        DO $$
        DECLARE
            offender text;
        BEGIN
            SELECT r.rolname INTO offender
            FROM pg_shdepend d
            JOIN pg_database db ON db.oid = d.dbid AND db.datname = current_database()
            JOIN pg_roles r ON r.oid = d.refobjid
            WHERE d.refclassid = 'pg_authid'::regclass
              AND r.rolname IN ('disputes_app', 'disputes_relay', 'disputes_maintenance', 'disputes_owner')
              AND NOT (d.classid = 'pg_namespace'::regclass AND d.objid = 'disputes'::regnamespace)
              AND NOT (d.classid = 'pg_class'::regclass
                       AND d.objid IN (SELECT oid FROM pg_class WHERE relnamespace = 'disputes'::regnamespace))
              AND NOT (d.classid = 'pg_proc'::regclass
                       AND d.objid IN (SELECT oid FROM pg_proc WHERE pronamespace = 'disputes'::regnamespace))
              AND NOT (d.classid = 'pg_type'::regclass
                       AND d.objid IN (SELECT oid FROM pg_type WHERE typnamespace = 'disputes'::regnamespace))
            LIMIT 1;

            IF offender IS NULL THEN
                -- Rights on the database itself are recorded with the server, not with this database.
                SELECT a.grantee::regrole::text INTO offender
                FROM pg_database db, aclexplode(db.datacl) a
                WHERE db.datname = current_database()
                  AND a.grantee::regrole::text IN ('disputes_app', 'disputes_relay', 'disputes_maintenance', 'disputes_owner')
                  AND a.privilege_type = 'CREATE'
                LIMIT 1;
            END IF;

            IF offender IS NOT NULL THEN
                RAISE EXCEPTION 'Role % owns objects or holds rights outside the disputes schema; revoke them first', offender;
            END IF;
        END
        $$;
        """;
}
