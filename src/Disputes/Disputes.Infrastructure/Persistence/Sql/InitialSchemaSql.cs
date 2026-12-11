namespace DisputePortal.Disputes.Infrastructure.Persistence.Sql;

/// <summary>
/// SQL for the parts of the initial schema that EF Core migrations cannot express: the partitioned timeline table,
/// a covering index, append-only triggers and the database roles. The migration runs these in the order listed.
/// </summary>
internal static class InitialSchemaSql
{
    /// <summary>
    /// The client's Active and History lists: newest first, paged by (created_at, id). The included columns let
    /// PostgreSQL find and sort a page of the list from the index alone; the merchant name still comes from the row,
    /// because it lives in the transaction snapshot document.
    /// </summary>
    public const string CustomerListIndex = """
        CREATE INDEX ix_disputes_customer_created
            ON disputes.disputes (customer_id, created_at DESC, id DESC)
            INCLUDE (status, reference, reason, disputed_amount_minor, currency, sla_due_at);
        """;

    /// <summary>
    /// Raises an error for any change the trigger is attached to. Used to make the timeline and the audit trail
    /// append-only. Nobody needs to call it directly, so PUBLIC loses the right to.
    /// </summary>
    public const string RejectChangeFunction = """
        CREATE FUNCTION disputes.reject_change()
        RETURNS trigger
        LANGUAGE plpgsql
        AS $$
        BEGIN
            RAISE EXCEPTION '% is append-only: % is not allowed', TG_TABLE_NAME, TG_OP
                USING ERRCODE = 'insufficient_privilege';
        END
        $$;

        REVOKE EXECUTE ON FUNCTION disputes.reject_change() FROM PUBLIC;
        """;

    /// <summary>
    /// Timeline events, partitioned by month. Queries for one dispute stay fast as the table grows, and old months can
    /// be detached and archived after the retention period without a slow bulk delete. Events are written in the same
    /// transaction as their dispute, so no foreign key is needed; leaving it out keeps partitions easy to archive.
    /// The default partition catches any row outside the monthly partitions, so an insert never fails for lack of one.
    /// </summary>
    /// <remarks>
    /// Row triggers on the parent apply to every partition. Statement triggers do not, so each partition, including
    /// the default one, gets its own TRUNCATE trigger. The channel list is the names of <c>ContactChannel</c>; a
    /// storage test writes every value, so adding a channel without updating this list fails the build.
    /// </remarks>
    public const string DisputeEventsTable = """
        CREATE TABLE disputes.dispute_events (
            id             uuid        NOT NULL,
            dispute_id     uuid        NOT NULL,
            occurred_at    timestamptz NOT NULL,
            type           text        NOT NULL,
            actor_type     text        NOT NULL,
            actor_id       text        NOT NULL,
            sequence       integer     NOT NULL,
            channel        text        NOT NULL,
            data           jsonb       NOT NULL,
            schema_version smallint    NOT NULL DEFAULT 1,
            CONSTRAINT pk_dispute_events PRIMARY KEY (id, occurred_at),
            CONSTRAINT ck_dispute_events_sequence CHECK (sequence > 0),
            CONSTRAINT ck_dispute_events_channel
                CHECK (channel IN ('Online', 'Chat', 'CallCentre', 'Branch', 'Workbench', 'Automated'))
        ) PARTITION BY RANGE (occurred_at);

        CREATE INDEX ix_dispute_events_dispute ON disputes.dispute_events (dispute_id, occurred_at);

        CREATE TABLE disputes.dispute_events_default PARTITION OF disputes.dispute_events DEFAULT;

        CREATE TRIGGER dispute_events_append_only
            BEFORE UPDATE OR DELETE ON disputes.dispute_events
            FOR EACH ROW EXECUTE FUNCTION disputes.reject_change();

        CREATE TRIGGER dispute_events_no_truncate
            BEFORE TRUNCATE ON disputes.dispute_events
            FOR EACH STATEMENT EXECUTE FUNCTION disputes.reject_change();

        CREATE TRIGGER no_truncate
            BEFORE TRUNCATE ON disputes.dispute_events_default
            FOR EACH STATEMENT EXECUTE FUNCTION disputes.reject_change();
        """;

    /// <summary>
    /// Creates monthly partitions from the current month up to <c>months_ahead</c> months ahead, named
    /// dispute_events_YYYY_MM, with month boundaries at midnight UTC. Safe to run repeatedly; a scheduled job calls it
    /// so partitions always exist well in advance.
    /// </summary>
    /// <remarks>
    /// PostgreSQL refuses to create a month's partition while the default partition already holds rows for that month,
    /// which only happens if the job has not run for a long time. Such a month is skipped with a warning instead of
    /// failing the whole run, so every other month is still created. Each month is created on its own for the same
    /// reason. The function runs with its owner's rights and a fixed search path, and only the maintenance role may
    /// call it. Its time zone and date style are pinned too: the boundaries are built as text, and a caller's own
    /// settings would otherwise shift them.
    /// </remarks>
    public const string PartitionFunction = """
        CREATE FUNCTION disputes.create_dispute_event_partitions(months_ahead integer)
        RETURNS integer
        LANGUAGE plpgsql
        SECURITY DEFINER
        SET search_path = pg_catalog, pg_temp
        SET TimeZone = 'UTC'
        SET DateStyle = 'ISO, YMD'
        AS $$
        DECLARE
            month_start    timestamptz;
            month_end      timestamptz;
            partition_name text;
            skipped        integer := 0;
        BEGIN
            IF months_ahead IS NULL OR months_ahead NOT BETWEEN 0 AND 36 THEN
                RAISE EXCEPTION 'months_ahead must be between 0 and 36, not %', months_ahead;
            END IF;

            FOR i IN 0..months_ahead LOOP
                month_start := (date_trunc('month', now() AT TIME ZONE 'UTC') + make_interval(months => i)) AT TIME ZONE 'UTC';
                month_end := (date_trunc('month', now() AT TIME ZONE 'UTC') + make_interval(months => i + 1)) AT TIME ZONE 'UTC';
                partition_name := 'dispute_events_' || to_char(month_start AT TIME ZONE 'UTC', 'YYYY_MM');

                CONTINUE WHEN to_regclass('disputes.' || partition_name) IS NOT NULL;

                IF EXISTS (
                    SELECT 1 FROM disputes.dispute_events_default
                    WHERE occurred_at >= month_start AND occurred_at < month_end
                ) THEN
                    RAISE WARNING 'Partition % was not created: the default partition already holds rows for that month', partition_name;
                    skipped := skipped + 1;
                    CONTINUE;
                END IF;

                BEGIN
                    EXECUTE format(
                        'CREATE TABLE disputes.%I PARTITION OF disputes.dispute_events FOR VALUES FROM (%L) TO (%L)',
                        partition_name, month_start, month_end);
                    EXECUTE format(
                        'CREATE TRIGGER no_truncate BEFORE TRUNCATE ON disputes.%I FOR EACH STATEMENT EXECUTE FUNCTION disputes.reject_change()',
                        partition_name);
                EXCEPTION WHEN OTHERS THEN
                    RAISE WARNING 'Partition % was not created: %', partition_name, SQLERRM;
                    skipped := skipped + 1;
                END;
            END LOOP;

            -- The number of months that still have no partition. A scheduled run alerts when it is not zero.
            RETURN skipped;
        END
        $$;

        REVOKE EXECUTE ON FUNCTION disputes.create_dispute_event_partitions(integer) FROM PUBLIC;

        SELECT disputes.create_dispute_event_partitions(12);
        """;

    /// <summary>
    /// The audit trail is append-only for every role, including the table owner. Someone with the rights to disable a
    /// trigger could still change a row; the hash chain then shows exactly where (see AuditRecord for its limits).
    /// </summary>
    public const string AuditTriggers = """
        CREATE TRIGGER audit_records_append_only
            BEFORE UPDATE OR DELETE ON disputes.audit_records
            FOR EACH ROW EXECUTE FUNCTION disputes.reject_change();

        CREATE TRIGGER audit_records_no_truncate
            BEFORE TRUNCATE ON disputes.audit_records
            FOR EACH STATEMENT EXECUTE FUNCTION disputes.reject_change();
        """;

    /// <summary>
    /// The roles the running system uses, all without a login of their own: each environment's setup creates login
    /// users that are members of them.
    /// <list type="bullet">
    /// <item><c>disputes_app</c> (the API): reads and adds disputes, but may only update the columns a dispute's life
    /// changes, never who it belongs to, the amount or when it was lodged. It can only add to the timeline and the
    /// audit trail, and cannot delete anything or change the schema.</item>
    /// <item><c>disputes_maintenance</c> (scheduled jobs): may only run the partition function.</item>
    /// <item><c>disputes_owner</c>: owns the timeline and the partition function, so the function runs with the right
    /// to add a partition and nothing more. Never a login.</item>
    /// </list>
    /// Migrations run separately, as the schema owner.
    /// </summary>
    public const string Roles = """
        DO $$
        DECLARE
            role_name text;
        BEGIN
            -- Roles are shared by every database on the server, so one may already exist. Build on it only if it has
            -- no more power than this migration would give it.
            FOREACH role_name IN ARRAY ARRAY['disputes_app', 'disputes_maintenance', 'disputes_owner'] LOOP
                IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = role_name) THEN
                    EXECUTE format('CREATE ROLE %I NOLOGIN', role_name);
                ELSIF EXISTS (
                    SELECT 1 FROM pg_roles
                    WHERE rolname = role_name
                      AND (rolcanlogin OR rolsuper OR rolcreaterole OR rolcreatedb OR rolbypassrls OR rolreplication)
                ) THEN
                    RAISE EXCEPTION 'Role % already exists with login or administrative rights; it must be a plain NOLOGIN role', role_name;
                END IF;
            END LOOP;
        END
        $$;

        GRANT USAGE ON SCHEMA disputes TO disputes_app, disputes_maintenance;

        GRANT SELECT, INSERT ON disputes.disputes TO disputes_app;
        GRANT UPDATE (
            status, outcome, assigned_agent_id, declined_by_agent_id, declined_at, client_info_due_at, sla_due_at,
            approval_requested_by, approval_decided_by, appealed_at, hardship_declared_at, priority, timeline_length,
            updated_at, closed_at, version
        ) ON disputes.disputes TO disputes_app;
        GRANT SELECT, INSERT ON disputes.dispute_events TO disputes_app;
        -- Every column except recorded_at, which is always the database's own clock.
        GRANT SELECT ON disputes.audit_records TO disputes_app;
        GRANT INSERT (
            seq, position, occurred_at, actor_type, actor_id, action, entity_type, entity_id, data, trace_id, prev_hash, hash
        ) ON disputes.audit_records TO disputes_app;
        GRANT USAGE ON SEQUENCE disputes.dispute_reference_seq TO disputes_app;

        GRANT EXECUTE ON FUNCTION disputes.create_dispute_event_partitions(integer) TO disputes_maintenance;

        -- The partition function runs with its owner's rights (SECURITY DEFINER). It and the timeline it manages
        -- belong to disputes_owner, which can create partitions of the timeline and nothing more, instead of to the
        -- superuser who ran this migration. Partitions it creates belong to it too.
        GRANT USAGE, CREATE ON SCHEMA disputes TO disputes_owner;
        GRANT SELECT ON disputes.dispute_events_default TO disputes_owner;
        GRANT EXECUTE ON FUNCTION disputes.reject_change() TO disputes_owner;
        ALTER TABLE disputes.dispute_events OWNER TO disputes_owner;
        ALTER FUNCTION disputes.create_dispute_event_partitions(integer) OWNER TO disputes_owner;
        """;
}
