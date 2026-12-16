using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using DisputePortal.Notifications.Persistence;
using DisputePortal.Notifications.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(NotificationsDatabase))]

namespace DisputePortal.Notifications.Tests;

/// <summary>
/// A real PostgreSQL database with the notifications migrations applied, shared by the tests in this project, and a
/// login in the service's own role. As for the disputes tests: TEST_POSTGRES_CONNECTION, or the pinned image started
/// by Testcontainers; each run gets its own database and login and removes both.
/// </summary>
public sealed class NotificationsDatabase : IAsyncLifetime
{
    private const string Image =
        "postgres:18.7-alpine@sha256:4239b4eefbca93fc6c8acc998198c6fdccfdf74d1c05f4aebf882998bdc01411";

    private PostgreSqlContainer? _container;
    private string _adminConnectionString = string.Empty;
    private string _databaseName = string.Empty;
    private string _login = string.Empty;

    /// <summary>Connects as the schema owner, the account migrations run as.</summary>
    public string OwnerConnectionString { get; private set; } = string.Empty;

    /// <summary>Connects as a login in notifications_app, like the running service.</summary>
    public string AppConnectionString { get; private set; } = string.Empty;

    public async ValueTask InitializeAsync()
    {
        _adminConnectionString = Environment.GetEnvironmentVariable("TEST_POSTGRES_CONNECTION") ?? await StartContainerAsync();

        var suffix = Guid.NewGuid().ToString("N")[..12];
        _databaseName = $"notifications_test_{suffix}";
        _login = $"notifications_test_{suffix}";
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

        await ExecuteAsync(_adminConnectionString, $"CREATE DATABASE {_databaseName}");
        OwnerConnectionString = new NpgsqlConnectionStringBuilder(_adminConnectionString) { Database = _databaseName }.ConnectionString;

        await using (var services = new ServiceCollection()
            .AddLogging(logging => logging.SetMinimumLevel(LogLevel.Warning))
            .AddNotificationsPersistence(OwnerConnectionString)
            .BuildServiceProvider())
        {
            await services.MigrateNotificationsDatabaseAsync();
        }

        await ExecuteAsync(OwnerConnectionString,
            $"CREATE ROLE {_login} LOGIN PASSWORD '{password}' IN ROLE {NotificationsDbContext.AppRole}");
        AppConnectionString = new NpgsqlConnectionStringBuilder(OwnerConnectionString) { Username = _login, Password = password }.ConnectionString;
    }

    public async ValueTask DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        if (_databaseName.Length > 0)
        {
            await ExecuteAsync(_adminConnectionString, $"DROP DATABASE IF EXISTS {_databaseName} WITH (FORCE)");
        }

        if (_login.Length > 0)
        {
            await ExecuteAsync(_adminConnectionString, $"DROP ROLE IF EXISTS {_login}");
        }

        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    /// <summary>A new context connected as the service's own login.</summary>
    internal NotificationsDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<NotificationsDbContext>();
        NotificationsPersistence.Configure(options, AppConnectionString);
        return new NotificationsDbContext(options.Options);
    }

    /// <summary>Runs SQL as the service's login, or as the owner. Throws <see cref="PostgresException"/> when refused.</summary>
    /// <summary>An empty database of its own, as the owner, dropped when disposed.</summary>
    public async Task<(string ConnectionString, IAsyncDisposable Drop)> CreateScratchDatabaseAsync()
    {
        var name = $"notifications_scratch_{Guid.NewGuid().ToString("N")[..12]}";
        await ExecuteAsync(_adminConnectionString, $"CREATE DATABASE {name}");
        var connectionString = new NpgsqlConnectionStringBuilder(_adminConnectionString) { Database = name }.ConnectionString;
        return (connectionString, new Dropper(async () =>
        {
            NpgsqlConnection.ClearAllPools();
            await ExecuteAsync(_adminConnectionString, $"DROP DATABASE IF EXISTS {name} WITH (FORCE)");
        }));
    }

    /// <summary>
    /// A migrated database of its own with its own login in the service's role, dropped when disposed: for tests that
    /// count everything in the outbox, which other tests would otherwise add to while they run.
    /// </summary>
    public async Task<IsolatedDatabase> CreateMigratedDatabaseAsync()
    {
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var name = $"notifications_own_{suffix}";
        var login = $"notifications_own_{suffix}";
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

        await ExecuteAsync(_adminConnectionString, $"CREATE DATABASE {name}");
        var owner = new NpgsqlConnectionStringBuilder(_adminConnectionString) { Database = name }.ConnectionString;
        await using (var services = new ServiceCollection()
            .AddLogging(logging => logging.SetMinimumLevel(LogLevel.Warning))
            .AddNotificationsPersistence(owner)
            .BuildServiceProvider())
        {
            await services.MigrateNotificationsDatabaseAsync();
        }

        await ExecuteAsync(owner, $"CREATE ROLE {login} LOGIN PASSWORD '{password}' IN ROLE {NotificationsDbContext.AppRole}");
        var app = new NpgsqlConnectionStringBuilder(owner) { Username = login, Password = password }.ConnectionString;
        return new IsolatedDatabase(owner, app, async () =>
        {
            NpgsqlConnection.ClearAllPools();
            await ExecuteAsync(_adminConnectionString, $"DROP DATABASE IF EXISTS {name} WITH (FORCE)");
            await ExecuteAsync(_adminConnectionString, $"DROP ROLE IF EXISTS {login}");
        });
    }

    /// <summary>A database from <see cref="CreateMigratedDatabaseAsync"/>.</summary>
    public sealed class IsolatedDatabase(string ownerConnectionString, string appConnectionString, Func<Task> drop) : IAsyncDisposable
    {
        public string OwnerConnectionString { get; } = ownerConnectionString;

        public string AppConnectionString { get; } = appConnectionString;

        /// <summary>Runs SQL as the schema owner, for arranging what the service itself may not do.</summary>
        public Task ExecuteAsOwnerAsync(string sql) => ExecuteAsync(OwnerConnectionString, sql);

        public async ValueTask DisposeAsync() => await drop();
    }

    private sealed class Dropper(Func<Task> drop) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await drop();
    }

    public Task ExecuteAsync(string sql, bool asOwner = false) => ExecuteAsync(asOwner ? OwnerConnectionString : AppConnectionString, sql);

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test SQL is written in the tests; identifiers are generated by the fixture.")]
    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<string> StartContainerAsync()
    {
        _container = new PostgreSqlBuilder(Image).Build();
        await _container.StartAsync();
        return _container.GetConnectionString();
    }
}
