using System.Globalization;
using DisputePortal.Disputes.Domain;
using DisputePortal.Disputes.Infrastructure.Persistence;
using DisputePortal.Disputes.Infrastructure.Persistence.Sql;
using Npgsql;
using static DisputePortal.Disputes.Infrastructure.Tests.TestDisputes;

namespace DisputePortal.Disputes.Infrastructure.Tests;

/// <summary>
/// What the database itself refuses. The application role gets only the rights its work needs, and the history refuses
/// UPDATE, DELETE and TRUNCATE even from the schema owner. An owner or superuser can still detach a partition or disable
/// a trigger; the audit chain shows records edited that way, and the planned signed copy of chain heads covers the rest.
/// </summary>
public sealed class DatabasePermissionTests(PostgresDatabase database)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("UPDATE disputes.audit_records SET actor_id = 'someone-else' WHERE entity_id = @id")]
    [InlineData("DELETE FROM disputes.audit_records WHERE entity_id = @id")]
    [InlineData("TRUNCATE disputes.audit_records")]
    public async Task Nobody_can_change_or_remove_the_audit_trail_not_even_the_owner(string sql)
    {
        var dispute = await LodgeAsync();

        var refused = await Should.ThrowAsync<PostgresException>(() => database.ExecuteAsync(sql, asOwner: true, Id(dispute.Id)));

        refused.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        refused.MessageText.ShouldContain("append-only");
    }

    [Theory]
    [InlineData("UPDATE disputes.dispute_events SET actor_id = 'someone-else' WHERE dispute_id = @id")]
    [InlineData("DELETE FROM disputes.dispute_events WHERE dispute_id = @id")]
    [InlineData("TRUNCATE disputes.dispute_events")]
    [InlineData("TRUNCATE disputes.dispute_events_default")]
    public async Task Nobody_can_change_or_remove_the_timeline_not_even_the_owner(string sql)
    {
        var dispute = await LodgeAsync();

        var refused = await Should.ThrowAsync<PostgresException>(() => database.ExecuteAsync(sql, asOwner: true, Id(dispute.Id)));

        refused.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        refused.MessageText.ShouldContain("append-only");
    }

    [Fact]
    public async Task Each_monthly_timeline_partition_refuses_truncation_on_its_own()
    {
        // Statement triggers are not inherited by partitions, so each one must carry its own.
        var dispute = await LodgeAsync();
        var partition = $"disputes.dispute_events_{dispute.Events[0].OccurredAt.UtcDateTime:yyyy_MM}";

        var refused = await Should.ThrowAsync<PostgresException>(() =>
            database.ExecuteAsync($"TRUNCATE {partition}", asOwner: true));

        refused.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    public async Task The_application_login_is_not_a_superuser()
    {
        (await database.ScalarAsync<bool>("SELECT rolsuper FROM pg_roles WHERE rolname = current_user")).ShouldBeFalse();
    }

    [Theory]
    [InlineData("DELETE FROM disputes.disputes WHERE id = @id")]
    [InlineData("UPDATE disputes.dispute_events SET actor_id = 'someone-else' WHERE dispute_id = @id")]
    [InlineData("DELETE FROM disputes.dispute_events WHERE dispute_id = @id")]
    [InlineData("UPDATE disputes.audit_records SET actor_id = 'someone-else' WHERE entity_id = @id")]
    [InlineData("DELETE FROM disputes.audit_records WHERE entity_id = @id")]
    [InlineData("TRUNCATE disputes.disputes")]
    public async Task The_application_cannot_delete_disputes_or_rewrite_history(string sql)
    {
        var dispute = await LodgeAsync();

        (await Should.ThrowAsync<PostgresException>(() => database.ExecuteAsync(sql, parameters: [Id(dispute.Id)])))
            .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Theory]
    [InlineData("customer_id = gen_random_uuid()")]
    [InlineData("reference = 'DSP-2026-999999'")]
    [InlineData("transaction_id = 'TXN-OTHER'")]
    [InlineData("disputed_amount_minor = 1")]
    [InlineData("created_at = now()")]
    [InlineData("transaction_snapshot = '{}'")]
    [InlineData("account_id = 'ACC-OTHER'")]
    [InlineData("reason = 'DuplicateCharge'")]
    [InlineData("description = 'Something else.'")]
    [InlineData("currency = 'USD'")]
    [InlineData("id = gen_random_uuid()")]
    [InlineData("idempotency_key = '0193f1a2-5a1e-7000-8000-000000000099'")]
    [InlineData("request_fingerprint = '0000000000000000000000000000000000000000000000000000000000000000'")]
    public async Task The_application_cannot_change_whose_dispute_it_is_what_was_disputed_or_when(string change)
    {
        var dispute = await LodgeAsync();

        (await Should.ThrowAsync<PostgresException>(() =>
                database.ExecuteAsync($"UPDATE disputes.disputes SET {change} WHERE id = @id", parameters: [Id(dispute.Id)])))
            .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Theory]
    [InlineData("disputes.dispute_events", "UPDATE")]
    [InlineData("disputes.dispute_events", "DELETE")]
    [InlineData("disputes.dispute_events", "TRUNCATE")]
    [InlineData("disputes.audit_records", "UPDATE")]
    [InlineData("disputes.audit_records", "DELETE")]
    [InlineData("disputes.audit_records", "TRUNCATE")]
    [InlineData("disputes.disputes", "DELETE")]
    [InlineData("disputes.disputes", "TRUNCATE")]
    public async Task The_application_role_holds_no_privilege_to_rewrite_history(string table, string privilege) =>
        // Checked as a privilege, not by trying: a refused attempt could also come from the append-only triggers, and
        // this must hold even if a trigger is ever disabled.
        (await database.ScalarAsync<bool>(
            $"SELECT has_table_privilege('{DisputesDbContext.AppRole}', '{table}', '{privilege}')", asOwner: true))
            .ShouldBeFalse();

    [Fact]
    public async Task The_application_cannot_choose_when_an_audit_record_was_recorded()
    {
        // recorded_at is the database's own clock, the one time the application cannot backdate.
        (await database.ScalarAsync<bool>(
            $"SELECT has_column_privilege('{DisputesDbContext.AppRole}', 'disputes.audit_records', 'recorded_at', 'INSERT')",
            asOwner: true)).ShouldBeFalse();
        (await database.ScalarAsync<bool>(
            $"SELECT has_column_privilege('{DisputesDbContext.AppRole}', 'disputes.audit_records', 'hash', 'INSERT')",
            asOwner: true)).ShouldBeTrue();
    }

    [Fact]
    public async Task A_role_that_already_exists_with_more_power_than_it_should_stops_the_migration()
    {
        // Roles are shared by every database on the server. If disputes_app already exists and can log in or bypass
        // the rules, the migration must refuse to build on it rather than trust it silently.
        await database.ExecuteAsync($"ALTER ROLE {DisputesDbContext.AppRole} LOGIN", asOwner: true);
        try
        {
            var refused = await Should.ThrowAsync<PostgresException>(() =>
                database.ExecuteAsync(InitialSchemaSql.Roles, asOwner: true));
            refused.MessageText.ShouldContain(DisputesDbContext.AppRole);
        }
        finally
        {
            await database.ExecuteAsync($"ALTER ROLE {DisputesDbContext.AppRole} NOLOGIN", asOwner: true);
        }
    }

    [Fact]
    public async Task The_database_refuses_a_status_the_business_rules_do_not_know()
    {
        var dispute = await LodgeAsync();

        var refused = await Should.ThrowAsync<PostgresException>(() =>
            database.ExecuteAsync("UPDATE disputes.disputes SET status = 'Approved' WHERE id = @id", parameters: [Id(dispute.Id)]));

        refused.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        refused.ConstraintName.ShouldBe("ck_disputes_status");
    }

    [Fact]
    public async Task The_database_refuses_a_credit_decided_by_the_agent_who_asked_for_it()
    {
        var dispute = await LodgeAsync();

        var refused = await Should.ThrowAsync<PostgresException>(() => database.ExecuteAsync(
            "UPDATE disputes.disputes SET approval_requested_by = @agent, approval_decided_by = @agent WHERE id = @id",
            parameters: [Id(dispute.Id), new NpgsqlParameter("agent", AgentLerato)]));

        refused.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        refused.ConstraintName.ShouldBe("ck_disputes_four_eyes");
    }

    [Fact]
    public async Task The_database_refuses_a_credit_decision_with_no_recorded_request()
    {
        // NULL compared with anything is NULL, which a check constraint treats as a pass. The rule must say so explicitly.
        var dispute = await LodgeAsync();

        var refused = await Should.ThrowAsync<PostgresException>(() => database.ExecuteAsync(
            "UPDATE disputes.disputes SET approval_requested_by = NULL, approval_decided_by = @agent WHERE id = @id",
            parameters: [Id(dispute.Id), new NpgsqlParameter("agent", SupervisorJohan)]));

        refused.ConstraintName.ShouldBe("ck_disputes_four_eyes");
    }

    [Theory]
    [InlineData("status = 'Declined'", "ck_disputes_declined_has_date")]
    [InlineData("hardship_declared_at = now()", "ck_disputes_hardship_is_priority")]
    [InlineData("priority = 7", "ck_disputes_priority")]
    public async Task The_database_refuses_states_the_domain_could_never_produce(string change, string constraint)
    {
        var dispute = await LodgeAsync();

        var refused = await Should.ThrowAsync<PostgresException>(() =>
            database.ExecuteAsync($"UPDATE disputes.disputes SET {change} WHERE id = @id", parameters: [Id(dispute.Id)]));

        refused.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        refused.ConstraintName.ShouldBe(constraint);
    }

    [Fact]
    public async Task The_database_refuses_a_timeline_event_from_a_channel_the_domain_does_not_know()
    {
        var dispute = await LodgeAsync();

        var refused = await Should.ThrowAsync<PostgresException>(() => database.ExecuteAsync(
            """
            INSERT INTO disputes.dispute_events (id, dispute_id, occurred_at, sequence, type, actor_type, actor_id, channel, data)
            VALUES (gen_random_uuid(), @id, now(), 9, 'DisputeWithdrawn', 'Client', 'someone', 'Fax', '{}')
            """,
            parameters: [Id(dispute.Id)]));

        refused.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        refused.ConstraintName.ShouldBe("ck_dispute_events_channel");
    }

    [Fact]
    public async Task A_dispute_cannot_wait_for_approval_that_nobody_asked_for()
    {
        var dispute = await LodgeAsync();

        var refused = await Should.ThrowAsync<PostgresException>(() => database.ExecuteAsync(
            "UPDATE disputes.disputes SET status = 'PendingApproval' WHERE id = @id", parameters: [Id(dispute.Id)]));

        refused.ConstraintName.ShouldBe("ck_disputes_pending_approval_has_requester");
    }

    [Theory]
    [InlineData("CREATE TABLE disputes.shadow (id int)")]
    [InlineData("ALTER TABLE disputes.audit_records DISABLE TRIGGER audit_records_append_only")]
    [InlineData("DROP TABLE disputes.dispute_events_default")]
    [InlineData("SELECT disputes.create_dispute_event_partitions(1)")]
    public async Task The_application_cannot_change_the_schema_or_run_maintenance(string sql)
    {
        var refused = await Should.ThrowAsync<PostgresException>(() => database.ExecuteAsync(sql));

        refused.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    public async Task The_partition_function_runs_with_a_dedicated_owner_not_a_superuser()
    {
        // It is SECURITY DEFINER, so it runs with its owner's rights. Owned by the superuser who ran the migration, a
        // flaw in it would be a flaw with superuser power; owned by disputes_owner, it can only manage the timeline.
        (await database.ScalarAsync<string>(
            """
            SELECT r.rolname || ':' || r.rolsuper || ':' || r.rolcanlogin
            FROM pg_proc p JOIN pg_roles r ON r.oid = p.proowner
            WHERE p.proname = 'create_dispute_event_partitions'
            """,
            asOwner: true)).ShouldBe("disputes_owner:false:false");
    }

    [Fact]
    public async Task The_maintenance_role_can_create_partitions_which_refuse_truncation_like_the_others()
    {
        await database.ExecuteAsync(
            """
            SET ROLE disputes_maintenance;
            SELECT disputes.create_dispute_event_partitions(20);
            RESET ROLE;
            """,
            asOwner: true);

        // The partition for 20 months ahead now exists, belongs to disputes_owner and has its TRUNCATE trigger.
        var partition = await database.ScalarAsync<string>(
            "SELECT 'dispute_events_' || to_char(date_trunc('month', now() AT TIME ZONE 'UTC') + interval '20 months', 'YYYY_MM')",
            asOwner: true);
        (await database.ScalarAsync<string>(
            $"SELECT pg_get_userbyid(relowner) FROM pg_class WHERE relname = '{partition}'", asOwner: true))
            .ShouldBe("disputes_owner");
        (await database.ScalarAsync<long>(
            $"SELECT count(*) FROM pg_trigger WHERE tgname = 'no_truncate' AND tgrelid = 'disputes.{partition}'::regclass",
            asOwner: true)).ShouldBe(1);
    }

    [Fact]
    public async Task The_application_can_do_its_normal_work()
    {
        // The counterpart to the refusals above: every change a dispute goes through is allowed.
        var dispute = await LodgeAsync();
        await using (var context = database.CreateContext())
        {
            var loaded = context.Disputes.Single(d => d.Id == dispute.Id);
            loaded.DeclareHardship(Now);
            loaded.Claim(AgentLerato, Now);
            loaded.ChangeResolutionDate(AgentLerato, Now.AddDays(40), "Waiting for the merchant.", Policy, Now);
            loaded.Uphold(AgentLerato, Policy, Now);
            await context.SaveChangesAsync(Token);
        }

        await using (var context = database.CreateContext())
        {
            var loaded = context.Disputes.Single(d => d.Id == dispute.Id);
            loaded.ApproveCredit(SupervisorJohan, Now);
            loaded.CompleteResolution(DisputeOutcome.Refunded, Now);
            await context.SaveChangesAsync(Token);
        }

        await using var check = database.CreateContext();
        check.Disputes.Single(d => d.Id == dispute.Id).Status.ShouldBe(DisputeStatus.Closed);
    }

    [Theory]
    [InlineData("SELECT count(*) FROM disputes.outbox_messages")]
    [InlineData("UPDATE disputes.outbox_messages SET published_at = now()")]
    [InlineData("DELETE FROM disputes.outbox_messages")]
    [InlineData("TRUNCATE disputes.outbox_messages")]
    public async Task The_application_can_queue_events_but_cannot_read_mark_or_remove_them(string sql)
    {
        // A compromised API cannot see what is queued, hide an event by marking it sent, or delete one.
        await LodgeAsync();

        (await Should.ThrowAsync<PostgresException>(() => database.ExecuteAsync(sql))).SqlState
            .ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    public async Task The_application_cannot_queue_an_event_that_claims_to_be_sent_already()
    {
        var refused = await Should.ThrowAsync<PostgresException>(() => database.ExecuteAsync(
            """
            INSERT INTO disputes.outbox_messages (id, topic, message_key, key_sequence, message_type, payload, occurred_at, published_at)
            VALUES (gen_random_uuid(), 't', 'k', 1, 'm', '{}', now(), now())
            """));

        refused.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Theory]
    [InlineData("SELECT count(*) FROM disputes.disputes")]
    [InlineData("SELECT count(*) FROM disputes.dispute_events")]
    [InlineData("SELECT count(*) FROM disputes.audit_records")]
    [InlineData("INSERT INTO disputes.outbox_messages (id, topic, message_key, key_sequence, message_type, payload, occurred_at) VALUES (gen_random_uuid(), 't', 'k', 1, 'm', '{}', now())")]
    [InlineData("UPDATE disputes.outbox_messages SET payload = '{}'")]
    [InlineData("TRUNCATE disputes.outbox_messages")]
    [InlineData("DELETE FROM disputes.outbox_messages")]
    [InlineData("DELETE FROM disputes.outbox_messages WHERE failed_at IS NOT NULL")]
    public async Task The_relay_can_only_read_the_outbox_and_record_delivery(string sql)
    {
        // The relay needs nothing else: it cannot read disputes, forge an event or change one that is queued.
        (await Should.ThrowAsync<PostgresException>(() => database.ExecuteAsRelayAsync(sql))).SqlState
            .ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    public async Task The_relay_can_do_its_normal_work()
    {
        var dispute = await LodgeAsync();
        var id = new NpgsqlParameter("id", dispute.Events.Single().Id);

        (await database.ScalarAsRelayAsync<string>(
            "SELECT message_type FROM disputes.outbox_messages WHERE id = @id", id)).ShouldBe("dispute-event.v1");
        await database.ExecuteAsRelayAsync(
            """
            UPDATE disputes.outbox_messages
            SET attempts = attempts + 1, next_attempt_at = now(), last_error = 'broker unavailable'
            WHERE id = @id
            """,
            new NpgsqlParameter("id", dispute.Events.Single().Id));
        await database.ExecuteAsRelayAsync(
            "UPDATE disputes.outbox_messages SET published_at = now() WHERE id = @id",
            new NpgsqlParameter("id", dispute.Events.Single().Id));

        // Eight days later, the retention function removes it.
        await database.ExecuteAsync(
            "UPDATE disputes.outbox_messages SET published_at = now() - interval '8 days' WHERE id = @id", asOwner: true,
            new NpgsqlParameter("id", dispute.Events.Single().Id));
        await database.ScalarAsRelayAsync<int>("SELECT disputes.delete_sent_outbox_messages(interval '7 days')");

        (await database.ScalarAsync<long>(
            "SELECT count(*) FROM disputes.outbox_messages WHERE id = @id", asOwner: true,
            new NpgsqlParameter("id", dispute.Events.Single().Id))).ShouldBe(0);
    }

    [Theory]
    [InlineData("1 hour")]
    [InlineData("0 seconds")]
    [InlineData("-7 days")]
    public async Task Sent_messages_are_kept_at_least_a_day_whatever_the_relay_asks(string olderThan)
    {
        var refused = await Should.ThrowAsync<PostgresException>(() =>
            database.ScalarAsRelayAsync<int>($"SELECT disputes.delete_sent_outbox_messages(interval '{olderThan}')"));

        refused.MessageText.ShouldContain("at least one day");
    }

    [Fact]
    public async Task The_retention_function_never_removes_a_waiting_or_set_aside_message()
    {
        var waiting = (await LodgeAsync()).Events.Single().Id;
        var setAside = (await LodgeAsync()).Events.Single().Id;
        await database.ExecuteAsync(
            "UPDATE disputes.outbox_messages SET enqueued_at = now() - interval '400 days', failed_at = now() - interval '300 days' WHERE id = @id",
            asOwner: true, new NpgsqlParameter("id", setAside));

        await database.ScalarAsRelayAsync<int>("SELECT disputes.delete_sent_outbox_messages(interval '1 day')");

        (await database.ScalarAsync<long>(
            "SELECT count(*) FROM disputes.outbox_messages WHERE id = ANY(@ids)", asOwner: true,
            new NpgsqlParameter("ids", new[] { waiting, setAside }))).ShouldBe(2);
    }

    [Fact]
    public async Task The_retention_function_runs_with_a_dedicated_owner_not_a_superuser()
    {
        (await database.ScalarAsync<string>(
            """
            SELECT r.rolname || ':' || r.rolsuper || ':' || r.rolcanlogin || ':' || p.prosecdef
            FROM pg_proc p JOIN pg_roles r ON r.oid = p.proowner
            WHERE p.proname = 'delete_sent_outbox_messages'
            """,
            asOwner: true)).ShouldBe("disputes_owner:false:false:true");
    }

    [Theory]
    [InlineData("'another-team.payments.v1', 'dispute-event.v1'", "ck_outbox_messages_topic")]
    [InlineData("'disputes.dispute-events.v1', 'payment-instruction.v1'", "ck_outbox_messages_message_type")]
    public async Task The_application_can_only_queue_dispute_events(string topicAndType, string constraint)
    {
        // Otherwise a compromised API could use the relay's Kafka rights to write to any topic.
        var refused = await Should.ThrowAsync<PostgresException>(() => database.ExecuteAsync(
            $"""
            INSERT INTO disputes.outbox_messages (id, topic, message_type, message_key, key_sequence, payload, occurred_at)
            VALUES (gen_random_uuid(), {topicAndType}, 'k', 1, '{"{}"}', now())
            """));

        refused.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        refused.ConstraintName.ShouldBe(constraint);
    }

    [Fact]
    public async Task A_system_role_that_inherits_rights_through_membership_stops_the_migration()
    {
        // Attributes alone looked fine: the relay role made a member of the application role would quietly gain the
        // API's rights.
        await database.ExecuteAsync($"GRANT {DisputesDbContext.AppRole} TO {DisputesDbContext.RelayRole}", asOwner: true);
        try
        {
            var refused = await Should.ThrowAsync<PostgresException>(() =>
                database.ExecuteAsync(OutboxSql.RoleMembershipCheck, asOwner: true));
            refused.MessageText.ShouldContain($"{DisputesDbContext.RelayRole} is a member of {DisputesDbContext.AppRole}");
        }
        finally
        {
            await database.ExecuteAsync($"REVOKE {DisputesDbContext.AppRole} FROM {DisputesDbContext.RelayRole}", asOwner: true);
        }
    }

    [Theory]
    [InlineData("CREATE TABLE public.left_behind (id int); GRANT SELECT ON public.left_behind TO {0}", "DROP TABLE public.left_behind")]
    [InlineData("CREATE SCHEMA left_behind AUTHORIZATION {0}", "DROP SCHEMA left_behind")]
    [InlineData("CREATE FUNCTION public.left_behind() RETURNS int LANGUAGE sql AS 'SELECT 1'; GRANT EXECUTE ON FUNCTION public.left_behind() TO {0}", "DROP FUNCTION public.left_behind()")]
    [InlineData("ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT SELECT ON TABLES TO {0}", "ALTER DEFAULT PRIVILEGES IN SCHEMA public REVOKE SELECT ON TABLES FROM {0}")]
    [InlineData("DO $$ BEGIN EXECUTE format('GRANT CREATE ON DATABASE %I TO {0}', current_database()); END $$", "DO $$ BEGIN EXECUTE format('REVOKE CREATE ON DATABASE %I FROM {0}', current_database()); END $$")]
    public async Task A_system_role_holding_anything_outside_the_disputes_schema_stops_the_migration(string grant, string undo)
    {
        // Roles are shared by every database on the server and may already exist. Checking their attributes and
        // memberships is not enough: a right granted on another schema, a default privilege or the right to create
        // schemas would survive the migrations unseen.
        foreach (var role in SystemRoles)
        {
            await database.ExecuteAsync(string.Format(CultureInfo.InvariantCulture, grant, role), asOwner: true);
            try
            {
                var refused = await Should.ThrowAsync<PostgresException>(() => database.ExecuteAsync(RoleSql.NothingElsewhere, asOwner: true));
                refused.MessageText.ShouldContain(role);
            }
            finally
            {
                await database.ExecuteAsync(string.Format(CultureInfo.InvariantCulture, undo, role), asOwner: true);
            }
        }
    }

    [Fact]
    public async Task The_system_roles_as_the_migrations_built_them_pass_the_check() =>
        await database.ExecuteAsync(RoleSql.NothingElsewhere, asOwner: true);

    private static readonly string[] SystemRoles = ["disputes_app", "disputes_relay", "disputes_maintenance", "disputes_owner"];

    [Fact]
    public async Task A_relay_role_that_already_exists_with_more_power_than_it_should_stops_the_migration()
    {
        await database.ExecuteAsync($"ALTER ROLE {DisputesDbContext.RelayRole} LOGIN", asOwner: true);
        try
        {
            var refused = await Should.ThrowAsync<PostgresException>(() =>
                database.ExecuteAsync(OutboxSql.Roles, asOwner: true));
            refused.MessageText.ShouldContain(DisputesDbContext.RelayRole);
        }
        finally
        {
            await database.ExecuteAsync($"ALTER ROLE {DisputesDbContext.RelayRole} NOLOGIN", asOwner: true);
        }
    }

    [Theory]
    [InlineData("published_at = now(), failed_at = now()", "ck_outbox_messages_published_or_failed")]
    [InlineData("attempts = -1", "ck_outbox_messages_attempts")]
    public async Task The_database_refuses_a_delivery_state_the_relay_could_never_produce(string change, string constraint)
    {
        var dispute = await LodgeAsync();

        var refused = await Should.ThrowAsync<PostgresException>(() => database.ExecuteAsRelayAsync(
            $"UPDATE disputes.outbox_messages SET {change} WHERE id = @id",
            new NpgsqlParameter("id", dispute.Events.Single().Id)));

        refused.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        refused.ConstraintName.ShouldBe(constraint);
    }

    private async Task<Dispute> LodgeAsync()
    {
        // R7,500: above the approval threshold, so the normal-work test goes through four eyes.
        var dispute = New(cents: 750_000);
        await using var context = database.CreateContext();
        context.Disputes.Add(dispute);
        await context.SaveChangesAsync(Token);
        return dispute;
    }
}
