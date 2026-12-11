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

    /// <summary>
    /// Applies pending migrations and exits. Run as a one-off job before a release (the API's --migrate command), never
    /// on application start-up: several instances starting together would race to migrate the same database.
    /// </summary>
    public static async Task MigrateDisputesDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DisputesDbContext>();
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<DisputesDbContext>>();

        var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
        LogApplying(logger, pending.Count, pending);
        await db.Database.MigrateAsync(cancellationToken);
        LogUpToDate(logger);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Applying {Count} pending migration(s): {Migrations}")]
    private static partial void LogApplying(ILogger logger, int count, IReadOnlyList<string> migrations);

    [LoggerMessage(Level = LogLevel.Information, Message = "Database is up to date")]
    private static partial void LogUpToDate(ILogger logger);

    internal static void Configure(DbContextOptionsBuilder options, string connectionString) =>
        options
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("ef_migrations_history", DisputesDbContext.Schema))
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
