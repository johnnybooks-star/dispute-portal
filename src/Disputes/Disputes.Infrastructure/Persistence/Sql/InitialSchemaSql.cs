namespace DisputePortal.Disputes.Infrastructure.Persistence.Sql;

/// <summary>
/// SQL for the parts of the initial schema that EF Core migrations cannot express: the partitioned timeline table,
/// a covering index, append-only triggers and the application's database role.
/// </summary>
internal static class InitialSchemaSql
{
    /// <summary>
    /// The client's Active and History lists: newest first, paged by (created_at, id). INCLUDE makes it a covering index,
    /// so a page of the list is read from the index alone without visiting the table.
    /// </summary>
    public const string CustomerListIndex = """
        CREATE INDEX ix_disputes_customer_created
            ON disputes.disputes (customer_id, created_at DESC, id DESC)
            INCLUDE (status, reference, reason, disputed_amount_minor);
        """;

    /// <summary>
    /// Timeline events, partitioned by month. Queries for one dispute stay fast as the table grows, and old months can be
    /// detached and archived after the retention period without a slow bulk delete. Events are written in the same
    /// transaction as their dispute, so no foreign key is needed; leaving it out keeps partitions easy to archive.
    /// The default partition catches any row outside the monthly partitions, so an insert never fails for lack of one.
    /// </summary>
    public const string DisputeEventsTable = """
        CREATE TABLE disputes.dispute_events (
            id             uuid        NOT NULL,
            dispute_id     uuid        NOT NULL,
            occurred_at    timestamptz NOT NULL,
            type           text        NOT NULL,
            actor_type     text        NOT NULL,
            actor_id       text        NOT NULL,
            data           jsonb       NOT NULL,
            schema_version smallint    NOT NULL DEFAULT 1,
            CONSTRAINT pk_dispute_events PRIMARY KEY (id, occurred_at)
        ) PARTITION BY RANGE (occurred_at);

        CREATE INDEX ix_dispute_events_dispute ON disputes.dispute_events (dispute_id, occurred_at);

        CREATE TABLE disputes.dispute_events_default PARTITION OF disputes.dispute_events DEFAULT;
        """;

    /// <summary>
    /// Creates monthly partitions from the current month up to <c>months_ahead</c> months ahead, named
    /// dispute_events_YYYY_MM. Safe to run repeatedly; a scheduled job calls it so partitions always exist in advance.
    /// Month boundaries are midnight UTC.
    /// </summary>
    public const string PartitionFunction = """
        CREATE FUNCTION disputes.create_dispute_event_partitions(months_ahead integer)
        RETURNS void
        LANGUAGE plpgsql
        AS $$
        DECLARE
            month_start timestamp;
        BEGIN
            FOR i IN 0..months_ahead LOOP
                month_start := date_trunc('month', now() AT TIME ZONE 'UTC') + make_interval(months => i);
                EXECUTE format(
                    'CREATE TABLE IF NOT EXISTS disputes.%I PARTITION OF disputes.dispute_events FOR VALUES FROM (%L) TO (%L)',
                    'dispute_events_' || to_char(month_start, 'YYYY_MM'),
                    month_start AT TIME ZONE 'UTC',
                    (month_start + interval '1 month') AT TIME ZONE 'UTC');
            END LOOP;
        END
        $$;

        SELECT disputes.create_dispute_event_partitions(3);
        """;

    /// <summary>
    /// The audit trail and the timeline are append-only. These triggers reject UPDATE, DELETE and TRUNCATE for every
    /// role, including the table owner. A superuser could still disable a trigger, which is why the audit records are
    /// also hash-chained: any change is detectable afterwards.
    /// </summary>
    public const string AppendOnlyTriggers = """
        CREATE FUNCTION disputes.reject_change()
        RETURNS trigger
        LANGUAGE plpgsql
        AS $$
        BEGIN
            RAISE EXCEPTION '% is append-only: % is not allowed', TG_TABLE_NAME, TG_OP
                USING ERRCODE = 'insufficient_privilege';
        END
        $$;

        CREATE TRIGGER audit_records_append_only
            BEFORE UPDATE OR DELETE ON disputes.audit_records
            FOR EACH ROW EXECUTE FUNCTION disputes.reject_change();

        CREATE TRIGGER audit_records_no_truncate
            BEFORE TRUNCATE ON disputes.audit_records
            FOR EACH STATEMENT EXECUTE FUNCTION disputes.reject_change();

        CREATE TRIGGER dispute_events_append_only
            BEFORE UPDATE OR DELETE ON disputes.dispute_events
            FOR EACH ROW EXECUTE FUNCTION disputes.reject_change();
        """;

    /// <summary>
    /// The role the running application uses: least privilege. It can read and write disputes but never delete them,
    /// and it can only add to the timeline and the audit trail. It cannot change the schema. Migrations run separately
    /// as the schema owner. Login users (one per environment) are made members of this role by the environment's setup.
    /// </summary>
    public const string ApplicationRole = """
        DO $$
        BEGIN
            IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'disputes_app') THEN
                CREATE ROLE disputes_app NOLOGIN;
            END IF;
        END
        $$;

        GRANT USAGE ON SCHEMA disputes TO disputes_app;
        GRANT SELECT, INSERT, UPDATE ON disputes.disputes TO disputes_app;
        GRANT SELECT, INSERT ON disputes.dispute_events TO disputes_app;
        GRANT SELECT, INSERT ON disputes.audit_records TO disputes_app;
        GRANT USAGE ON SEQUENCE disputes.dispute_reference_seq TO disputes_app;
        """;

    /// <summary>Removes everything above. The role is kept because roles are shared by every database on the server.</summary>
    public const string Down = """
        REVOKE ALL ON ALL TABLES IN SCHEMA disputes FROM disputes_app;
        REVOKE ALL ON ALL SEQUENCES IN SCHEMA disputes FROM disputes_app;
        REVOKE USAGE ON SCHEMA disputes FROM disputes_app;

        DROP TRIGGER IF EXISTS audit_records_append_only ON disputes.audit_records;
        DROP TRIGGER IF EXISTS audit_records_no_truncate ON disputes.audit_records;
        DROP TABLE IF EXISTS disputes.dispute_events;
        DROP FUNCTION IF EXISTS disputes.reject_change();
        DROP FUNCTION IF EXISTS disputes.create_dispute_event_partitions(integer);
        DROP INDEX IF EXISTS disputes.ix_disputes_customer_created;
        """;
}
