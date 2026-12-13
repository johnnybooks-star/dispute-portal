using DisputePortal.Disputes.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DisputePortal.Disputes.Infrastructure.Tests;

/// <summary>The schema is created by migrations alone, and the monthly timeline partitions look after themselves.</summary>
public sealed class MigrationTests(PostgresDatabase database)
{
    [Fact]
    public async Task Every_migration_is_applied_and_running_them_again_changes_nothing()
    {
        await using (var context = database.CreateContext(asOwner: true))
        {
            (await context.Database.GetPendingMigrationsAsync(TestContext.Current.CancellationToken)).ShouldBeEmpty();
        }

        await using var services = new ServiceCollection()
            .AddLogging()
            .AddDisputesPersistence(database.OwnerConnectionString, PostgresDatabase.Fingerprint)
            .BuildServiceProvider();
        await services.MigrateDisputesDatabaseAsync(TestContext.Current.CancellationToken);

        (await database.ScalarAsync<long>("SELECT count(*) FROM disputes.ef_migrations_history", asOwner: true))
            .ShouldBe(typeof(DisputesDbContext).Assembly.GetTypes().Count(t => t.IsSubclassOf(typeof(Microsoft.EntityFrameworkCore.Migrations.Migration))));
    }

    [Fact]
    public async Task Several_migrators_started_together_on_a_new_database_all_finish_and_apply_everything_once()
    {
        // During a deployment an old migration job can still be stopping while the next one starts. Each run holds an
        // advisory lock, so the others wait and then find nothing left to do. (Without it, CI caught two migrators
        // creating the same table.)
        await using var scratch = await database.CreateScratchDatabaseAsync();
        var migrators = Enumerable.Range(0, 4).Select(async _ =>
        {
            await using var services = new ServiceCollection()
                .AddLogging()
                .AddDisputesPersistence(scratch.ConnectionString, PostgresDatabase.Fingerprint)
                .BuildServiceProvider();
            await services.MigrateDisputesDatabaseAsync(TestContext.Current.CancellationToken);
        });

        await Task.WhenAll(migrators);

        await using var connection = new NpgsqlConnection(scratch.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var count = new NpgsqlCommand("SELECT count(*) FROM disputes.ef_migrations_history", connection);
        ((long)(await count.ExecuteScalarAsync(TestContext.Current.CancellationToken))!)
            .ShouldBe(typeof(DisputesDbContext).Assembly.GetTypes().Count(t => t.IsSubclassOf(typeof(Microsoft.EntityFrameworkCore.Migrations.Migration))));
    }

    [Fact]
    public async Task The_migrations_match_the_model()
    {
        // Fails if someone changes an entity or mapping without adding a migration.
        await using var context = database.CreateContext(asOwner: true);

        context.Database.HasPendingModelChanges().ShouldBeFalse();
    }

    [Fact]
    public async Task Partitions_exist_for_this_month_and_the_next_twelve()
    {
        var expected = await MonthPartitionNamesAsync(0, 12);

        var existing = await TimelinePartitionsAsync();

        existing.ShouldContain("dispute_events_default");
        expected.ShouldAllBe(name => existing.Contains(name));
    }

    [Fact]
    public async Task Running_partition_maintenance_again_is_safe()
    {
        var before = await TimelinePartitionsAsync();

        await database.ExecuteAsync("SELECT disputes.create_dispute_event_partitions(12)", asOwner: true);
        await database.ExecuteAsync("SELECT disputes.create_dispute_event_partitions(12)", asOwner: true);

        (await TimelinePartitionsAsync()).Count.ShouldBe(before.Count);
    }

    [Fact]
    public async Task A_month_that_already_has_rows_in_the_default_partition_is_skipped_instead_of_failing_the_run()
    {
        // An event dated 32 months ahead lands in the default partition, because no partition exists for that month.
        // PostgreSQL then refuses to create the month's partition. The run must skip that month and create the others.
        var months = await MonthPartitionNamesAsync(30, 33);
        await database.ExecuteAsync(
            """
            INSERT INTO disputes.dispute_events (id, dispute_id, occurred_at, sequence, type, actor_type, actor_id, channel, data)
            VALUES (gen_random_uuid(), gen_random_uuid(),
                    date_trunc('month', now() AT TIME ZONE 'UTC') AT TIME ZONE 'UTC' + interval '32 months 3 days',
                    1, 'Test', 'System', 'test', 'Automated', '{}')
            """,
            asOwner: true);

        // The run reports the month it skipped, so a scheduled job can alert instead of looking successful.
        (await database.ScalarAsync<int>("SELECT disputes.create_dispute_event_partitions(33)", asOwner: true)).ShouldBe(1);

        var existing = await TimelinePartitionsAsync();
        existing.ShouldContain(months[0]);
        existing.ShouldContain(months[1]);
        existing.ShouldNotContain(months[2]);
        existing.ShouldContain(months[3]);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(37)]
    public async Task Partition_maintenance_refuses_a_horizon_outside_three_years(int monthsAhead) =>
        (await Should.ThrowAsync<PostgresException>(() =>
            database.ExecuteAsync($"SELECT disputes.create_dispute_event_partitions({monthsAhead})", asOwner: true)))
            .MessageText.ShouldContain("months_ahead");

    [Fact]
    public async Task Partition_boundaries_are_midnight_utc_whatever_the_caller_s_session_settings()
    {
        // The function builds its boundaries as text. Without pinned settings, a caller's time zone and date style
        // would shift them, and later months would overlap and be skipped.
        await database.ExecuteAsync(
            """
            SET TimeZone = 'Asia/Kolkata';
            SET DateStyle = 'Postgres, DMY';
            SELECT disputes.create_dispute_event_partitions(24);
            """,
            asOwner: true);

        await using var connection = new NpgsqlConnection(
            new NpgsqlConnectionStringBuilder(database.OwnerConnectionString) { Timezone = "UTC" }.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            """
            SELECT count(*)
            FROM pg_inherits
            JOIN pg_class parent ON parent.oid = pg_inherits.inhparent
            JOIN pg_class child ON child.oid = pg_inherits.inhrelid
            WHERE parent.relname = 'dispute_events'
              AND child.relname <> 'dispute_events_default'
              AND pg_get_expr(child.relpartbound, child.oid)
                  NOT LIKE 'FOR VALUES FROM (''____-__-01 00:00:00+00'') TO (''____-__-01 00:00:00+00'')'
            """,
            connection);

        ((long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!).ShouldBe(0);
        (await TimelinePartitionsAsync()).Count.ShouldBeGreaterThanOrEqualTo(25);
    }

    [Fact]
    public void The_initial_migration_cannot_be_rolled_back() =>
        // Rolling it back would delete the audit trail.
        Should.Throw<NotSupportedException>(() => new Persistence.Migrations.InitialSchema().DownOperations);

    [Fact]
    public void The_outbox_migration_cannot_be_rolled_back() =>
        // Rolling it back would drop events not yet sent. Migrations only move forward (ADR-0013).
        Should.Throw<NotSupportedException>(() => new Persistence.Migrations.AddOutbox().DownOperations);

    [Fact]
    public void The_outbox_payload_migration_cannot_be_rolled_back() =>
        Should.Throw<NotSupportedException>(() => new Persistence.Migrations.OutboxPayloadAsWritten().DownOperations);

    [Fact]
    public void The_outbox_hardening_migration_cannot_be_rolled_back() =>
        Should.Throw<NotSupportedException>(() => new Persistence.Migrations.OutboxHardening().DownOperations);

    private async Task<List<string>> TimelinePartitionsAsync()
    {
        await using var connection = new NpgsqlConnection(database.OwnerConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT child.relname
            FROM pg_inherits
            JOIN pg_class parent ON parent.oid = pg_inherits.inhparent
            JOIN pg_class child ON child.oid = pg_inherits.inhrelid
            WHERE parent.relname = 'dispute_events'
            """,
            connection);
        await using var reader = await command.ExecuteReaderAsync();
        var names = new List<string>();
        while (await reader.ReadAsync())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    /// <summary>Partition names for the given months from now, by the database's clock in UTC.</summary>
    private async Task<List<string>> MonthPartitionNamesAsync(int from, int to)
    {
        var names = new List<string>();
        for (var month = from; month <= to; month++)
        {
            names.Add(await database.ScalarAsync<string>(
                """
                SELECT 'dispute_events_'
                    || to_char(date_trunc('month', now() AT TIME ZONE 'UTC') + make_interval(months => @m), 'YYYY_MM')
                """,
                parameters: [new NpgsqlParameter("m", month)]));
        }

        return names;
    }
}
