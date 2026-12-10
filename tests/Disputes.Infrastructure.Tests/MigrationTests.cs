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
            .AddDisputesPersistence(database.OwnerConnectionString)
            .BuildServiceProvider();
        await services.MigrateDisputesDatabaseAsync(TestContext.Current.CancellationToken);

        (await database.ScalarAsync<long>("SELECT count(*) FROM disputes.ef_migrations_history", asOwner: true)).ShouldBe(1);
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
        // An event dated 20 months ahead lands in the default partition, because no partition exists for that month.
        // PostgreSQL then refuses to create the month's partition. The run must skip that month and create the others.
        var months = await MonthPartitionNamesAsync(18, 21);
        await database.ExecuteAsync(
            """
            INSERT INTO disputes.dispute_events (id, dispute_id, occurred_at, type, actor_type, actor_id, data)
            VALUES (gen_random_uuid(), gen_random_uuid(),
                    date_trunc('month', now() AT TIME ZONE 'UTC') AT TIME ZONE 'UTC' + interval '20 months 3 days',
                    'Test', 'System', 'test', '{}')
            """,
            asOwner: true);

        await database.ExecuteAsync("SELECT disputes.create_dispute_event_partitions(21)", asOwner: true);

        var existing = await TimelinePartitionsAsync();
        existing.ShouldContain(months[0]);
        existing.ShouldContain(months[1]);
        existing.ShouldNotContain(months[2]);
        existing.ShouldContain(months[3]);
    }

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
