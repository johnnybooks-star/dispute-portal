using DisputePortal.Disputes.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DisputePortal.Disputes.Infrastructure.Persistence;

public static partial class PersistenceRegistration
{
    /// <summary>Registers the disputes database for the given connection string and audit fingerprint key.</summary>
    public static IServiceCollection AddDisputesPersistence(
        this IServiceCollection services, string connectionString, AuditFingerprint fingerprint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentNullException.ThrowIfNull(fingerprint);
        services.AddSingleton(fingerprint);
        services.AddDbContext<DisputesDbContext>(options => Configure(options, connectionString));
        services.AddScoped<IDisputeStore, DisputeStore>();
        return services;
    }

    /// <summary>Runs the SLA sweep in the background on every instance; only one sweeps at a time.</summary>
    public static IServiceCollection AddSlaSweeper(this IServiceCollection services, SlaSweeperOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        services.AddScoped<SlaSweep>();
        if (options.Enabled)
        {
            services.AddSingleton(options);
            services.AddHostedService<SlaSweeper>();
        }

        return services;
    }

    // pg_advisory_lock key for "only one migrator at a time": the bytes of "disputes" read as a number.
    private const long MigrationLockKey = 0x6469737075746573;

    /// <summary>
    /// Applies pending migrations and exits. Run as a one-off job before a release (the API's --migrate command), never
    /// on application start-up: several instances starting together would race to migrate the same database.
    /// </summary>
    /// <remarks>
    /// Two jobs can still overlap, for example when a deployment is retried while the previous job is stopping. The
    /// provider's own lock on the history table does not stop that (a test caught two migrators creating the same
    /// table), so the whole run holds a PostgreSQL advisory lock on the connection that migrates: the second job waits,
    /// then finds nothing left to do. The lock ends with the session, so a job that dies cannot leave it held.
    /// </remarks>
    public static async Task MigrateDisputesDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DisputesDbContext>();
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<DisputesDbContext>>();

        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_lock({MigrationLockKey})", cancellationToken);
            try
            {
                var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
                LogApplying(logger, pending.Count, pending);
                await db.Database.MigrateAsync(cancellationToken);
                LogUpToDate(logger);
            }
            finally
            {
                await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_unlock({MigrationLockKey})", CancellationToken.None);
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Applying {Count} pending migration(s): {Migrations}")]
    private static partial void LogApplying(ILogger logger, int count, IReadOnlyList<string> migrations);

    [LoggerMessage(Level = LogLevel.Information, Message = "Database is up to date")]
    private static partial void LogUpToDate(ILogger logger);

    internal static void Configure(DbContextOptionsBuilder options, string connectionString) =>
        options
            // A dispute loads with its timeline and documents in one query: a few dozen events and at most five
            // documents, so one round trip is cheaper than splitting, and it reads one consistent snapshot.
            .UseNpgsql(connectionString, npgsql => npgsql
                .MigrationsHistoryTable("ef_migrations_history", DisputesDbContext.Schema)
                .UseQuerySplittingBehavior(QuerySplittingBehavior.SingleQuery))
            .UseSnakeCaseNamingConvention();
}

/// <summary>
/// Lets the dotnet-ef tool build the model to create migrations. It never connects to a database.
/// </summary>
internal sealed class DisputesDbContextDesignTimeFactory : IDesignTimeDbContextFactory<DisputesDbContext>
{
    public DisputesDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<DisputesDbContext>();
        PersistenceRegistration.Configure(options, "Host=localhost;Database=disputes;Username=design-time-only");
        // Design-time tools build the model and never save, so a throwaway key is enough.
        return new DisputesDbContext(options.Options, AuditFingerprint.Ephemeral());
    }
}
