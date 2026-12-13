using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace DisputePortal.Notifications.Persistence;

internal static partial class NotificationsPersistence
{
    public static IServiceCollection AddNotificationsPersistence(this IServiceCollection services, string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        services.AddDbContext<NotificationsDbContext>(options => Configure(options, connectionString));
        return services;
    }

    /// <summary>
    /// Applies pending migrations. Run as a one-off job before a release (the service's --migrate command), connected as
    /// the schema owner, never on start-up: several instances starting together would race to migrate.
    /// </summary>
    public static async Task MigrateNotificationsDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NotificationsDbContext>();
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<NotificationsDbContext>>();

        // One migrator at a time, for the whole run, on the connection that migrates; see the disputes migrations
        // (PersistenceRegistration.MigrateDisputesDatabaseAsync) for why the provider's own lock is not enough.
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

    // pg_advisory_lock key for "only one notifications migrator at a time": the bytes of "notifies" as a number.
    private const long MigrationLockKey = 0x6E6F746966696573;

    public static void Configure(DbContextOptionsBuilder options, string connectionString) =>
        options
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("ef_migrations_history", NotificationsDbContext.Schema))
            .UseSnakeCaseNamingConvention();

    [LoggerMessage(Level = LogLevel.Information, Message = "Applying {Count} pending notifications migration(s): {Migrations}")]
    private static partial void LogApplying(ILogger logger, int count, IReadOnlyList<string> migrations);

    [LoggerMessage(Level = LogLevel.Information, Message = "The notifications database is up to date")]
    private static partial void LogUpToDate(ILogger logger);
}

/// <summary>Lets the dotnet-ef tool build the model to create migrations. It never connects to a database.</summary>
internal sealed class NotificationsDbContextDesignTimeFactory : IDesignTimeDbContextFactory<NotificationsDbContext>
{
    public NotificationsDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<NotificationsDbContext>();
        NotificationsPersistence.Configure(options, "Host=localhost;Database=disputes;Username=design-time-only");
        return new NotificationsDbContext(options.Options);
    }
}
