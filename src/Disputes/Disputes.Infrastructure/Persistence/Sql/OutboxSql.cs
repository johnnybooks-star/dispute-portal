namespace DisputePortal.Disputes.Infrastructure.Persistence.Sql;

/// <summary>
/// The outbox of integration events (ADR-0005), in SQL because its rights are per column: the application may only
/// add the message, and only the relay may read it and record what happened when it was sent.
/// </summary>
internal static class OutboxSql
{
    /// <summary>
    /// The table as the first outbox migration created it. Migrations that have run never change, so later changes are
    /// separate statements below (see <see cref="PayloadAsWritten"/>).
    /// One row per event. <c>key_sequence</c> is the message's place among messages with the same key (a dispute's
    /// timeline sequence), and the relay sends each key's messages in that order. It does not rely on
    /// <c>position</c> for that: rows written in one transaction get positions in whatever order EF Core inserts them,
    /// which is not the order they were added. <c>position</c> only orders different keys. Delivery columns are filled
    /// by the relay; a row is either published, failed (set aside for an operator), or pending.
    /// </summary>
    public const string Table = """
        CREATE TABLE disputes.outbox_messages (
            position        bigint GENERATED ALWAYS AS IDENTITY,
            id              uuid        NOT NULL,
            topic           text        NOT NULL,
            message_key     text        NOT NULL,
            key_sequence    integer     NOT NULL,
            message_type    text        NOT NULL,
            payload         jsonb       NOT NULL,
            trace_parent    text,
            occurred_at     timestamp with time zone NOT NULL,
            enqueued_at     timestamp with time zone NOT NULL DEFAULT clock_timestamp(),
            attempts        integer     NOT NULL DEFAULT 0,
            next_attempt_at timestamp with time zone,
            last_error      text,
            published_at    timestamp with time zone,
            failed_at       timestamp with time zone,
            CONSTRAINT pk_outbox_messages PRIMARY KEY (id),
            CONSTRAINT ux_outbox_messages_position UNIQUE (position),
            CONSTRAINT ux_outbox_messages_key_sequence UNIQUE (message_key, key_sequence),
            CONSTRAINT ck_outbox_messages_key_sequence CHECK (key_sequence > 0),
            CONSTRAINT ck_outbox_messages_attempts CHECK (attempts >= 0),
            CONSTRAINT ck_outbox_messages_published_or_failed CHECK (published_at IS NULL OR failed_at IS NULL),
            CONSTRAINT ck_outbox_messages_last_error_length CHECK (char_length(last_error) <= 2000)
        );

        -- What the relay reads on every poll: the pending rows, in order. Small, because sent rows leave it at once.
        -- The unique (message_key, key_sequence) index answers "is an earlier message for this key still pending?".
        CREATE INDEX ix_outbox_messages_pending ON disputes.outbox_messages (position)
            WHERE published_at IS NULL AND failed_at IS NULL;

        -- What the relay's retention clean-up reads: sent rows by age.
        CREATE INDEX ix_outbox_messages_published ON disputes.outbox_messages (published_at)
            WHERE published_at IS NOT NULL;
        """;

    /// <summary>
    /// The payload as <c>json</c> instead of <c>jsonb</c>, applied by the second outbox migration. <c>jsonb</c> stores
    /// parsed JSON and gives back its own rendering, with keys reordered and spaces added, so the bytes sent were not
    /// the bytes the contract wrote. <c>json</c> still checks the text is JSON and keeps it exactly. Nothing queries
    /// inside the payload, so nothing is lost.
    /// </summary>
    public const string PayloadAsWritten = """
        ALTER TABLE disputes.outbox_messages ALTER COLUMN payload TYPE json USING payload::json;
        """;

    /// <summary>
    /// Tightening after a review, applied by the third outbox migration:
    /// <list type="bullet">
    /// <item>Only the dispute event topic and message type can be queued, so a compromised API cannot use the relay to
    /// write to another team's topic with the relay's Kafka rights.</item>
    /// <item>The relay can no longer delete rows. It calls a function that removes only sent messages, older than a
    /// day by the database's clock, so a compromised relay cannot remove a message waiting to be sent or one set aside.
    /// The function belongs to <c>disputes_owner</c>, like the partition function, never to a superuser.</item>
    /// <item>None of the system's group roles may be a member of another role. Checking attributes alone missed a role
    /// that inherits rights through membership, for example a relay role made a member of the application role.</item>
    /// </list>
    /// </summary>
    public const string Hardening = """
        ALTER TABLE disputes.outbox_messages
            ADD CONSTRAINT ck_outbox_messages_topic CHECK (topic IN ('disputes.dispute-events.v1')),
            ADD CONSTRAINT ck_outbox_messages_message_type CHECK (message_type IN ('dispute-event.v1'));

        REVOKE DELETE ON disputes.outbox_messages FROM disputes_relay;
        GRANT SELECT, DELETE ON disputes.outbox_messages TO disputes_owner;

        CREATE FUNCTION disputes.delete_sent_outbox_messages(older_than interval)
            RETURNS integer
            LANGUAGE plpgsql
            SECURITY DEFINER
            SET search_path = pg_catalog, pg_temp
        AS $$
        DECLARE
            removed integer;
        BEGIN
            IF older_than IS NULL OR older_than < interval '1 day' THEN
                RAISE EXCEPTION 'Sent outbox messages are kept for at least one day, not %', older_than;
            END IF;

            DELETE FROM disputes.outbox_messages
            WHERE id IN (
                SELECT id FROM disputes.outbox_messages
                WHERE published_at IS NOT NULL AND published_at < clock_timestamp() - older_than
                ORDER BY published_at
                LIMIT 5000);
            GET DIAGNOSTICS removed = ROW_COUNT;
            RETURN removed;
        END
        $$;

        ALTER FUNCTION disputes.delete_sent_outbox_messages(interval) OWNER TO disputes_owner;
        REVOKE EXECUTE ON FUNCTION disputes.delete_sent_outbox_messages(interval) FROM PUBLIC;
        GRANT EXECUTE ON FUNCTION disputes.delete_sent_outbox_messages(interval) TO disputes_relay;
        """;

    /// <summary>
    /// Refuses to go on if any of the system's group roles is a member of another role, through which it would
    /// inherit more rights than the migrations give it. Login users are members of these roles; the roles themselves
    /// are members of nothing.
    /// </summary>
    public const string RoleMembershipCheck = """
        DO $$
        DECLARE
            offender text;
        BEGIN
            SELECT r.rolname || ' is a member of ' || g.rolname INTO offender
            FROM pg_auth_members m
            JOIN pg_roles r ON r.oid = m.member
            JOIN pg_roles g ON g.oid = m.roleid
            WHERE r.rolname IN ('disputes_app', 'disputes_relay', 'disputes_maintenance', 'disputes_owner')
            LIMIT 1;

            IF offender IS NOT NULL THEN
                RAISE EXCEPTION 'Role % and would inherit its rights; the system roles must not be members of other roles', offender;
            END IF;
        END
        $$;
        """;

    /// <summary>
    /// <list type="bullet">
    /// <item><c>disputes_app</c> (the API) may add a message, in the columns that describe it. It cannot read the
    /// outbox, mark a message sent or remove one, so a compromised API cannot hide an event.</item>
    /// <item><c>disputes_relay</c> (the worker) may read the outbox, record each delivery attempt and remove sent rows.
    /// It cannot add or change a message, and cannot read disputes, the timeline or the audit trail.</item>
    /// </list>
    /// </summary>
    public const string Roles = """
        DO $$
        BEGIN
            -- As in the first migration: build on an existing role only if it has no more power than this gives it.
            IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'disputes_relay') THEN
                CREATE ROLE disputes_relay NOLOGIN;
            ELSIF EXISTS (
                SELECT 1 FROM pg_roles
                WHERE rolname = 'disputes_relay'
                  AND (rolcanlogin OR rolsuper OR rolcreaterole OR rolcreatedb OR rolbypassrls OR rolreplication)
            ) THEN
                RAISE EXCEPTION 'Role disputes_relay already exists with login or administrative rights; it must be a plain NOLOGIN role';
            END IF;
        END
        $$;

        GRANT INSERT (id, topic, message_key, key_sequence, message_type, payload, trace_parent, occurred_at)
            ON disputes.outbox_messages TO disputes_app;

        GRANT USAGE ON SCHEMA disputes TO disputes_relay;
        GRANT SELECT, DELETE ON disputes.outbox_messages TO disputes_relay;
        GRANT UPDATE (attempts, next_attempt_at, last_error, published_at, failed_at)
            ON disputes.outbox_messages TO disputes_relay;
        """;
}
