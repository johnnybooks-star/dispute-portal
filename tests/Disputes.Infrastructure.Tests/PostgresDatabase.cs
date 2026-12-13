using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using DisputePortal.Disputes.Infrastructure.Persistence;
using DisputePortal.Disputes.Infrastructure.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(PostgresDatabase))]

namespace DisputePortal.Disputes.Infrastructure.Tests;

/// <summary>
/// A real PostgreSQL database with the migrations applied, shared by every test in this project.
/// </summary>
/// <remarks>
/// CI starts the same pinned image as docker compose, using Testcontainers. To run the tests without Docker, set
/// TEST_POSTGRES_CONNECTION to an administrator connection string for an existing server. Either way, each run gets
/// its own database and its own application login, and removes both at the end.
/// </remarks>
public sealed class PostgresDatabase : IAsyncLifetime
{
    // The same image, pinned by digest, as docker-compose.yml.
    private const string Image =
        "postgres:18.7-alpine@sha256:4239b4eefbca93fc6c8acc998198c6fdccfdf74d1c05f4aebf882998bdc01411";

    private PostgreSqlContainer? _container;
    private string _adminConnectionString = string.Empty;
    private string _databaseName = string.Empty;
    private string _appLogin = string.Empty;
    private string _relayLogin = string.Empty;

    /// <summary>Connects as the schema owner, the account migrations run as.</summary>
    public string OwnerConnectionString { get; private set; } = string.Empty;

    /// <summary>Connects as a login in the least-privilege application role, like the running API.</summary>
    public string AppConnectionString { get; private set; } = string.Empty;

    /// <summary>Connects as a login in the outbox relay role, like the running worker.</summary>
    public string RelayConnectionString { get; private set; } = string.Empty;

    public async ValueTask InitializeAsync()
    {
        _adminConnectionString = Environment.GetEnvironmentVariable("TEST_POSTGRES_CONNECTION") ?? await StartContainerAsync();

        var suffix = Guid.NewGuid().ToString("N")[..12];
        _databaseName = $"disputes_test_{suffix}";
        _appLogin = $"disputes_api_test_{suffix}";
        _relayLogin = $"disputes_worker_test_{suffix}";
        var appPassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var relayPassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

        await ExecuteAsync(_adminConnectionString, $"CREATE DATABASE {_databaseName}");
        OwnerConnectionString = new NpgsqlConnectionStringBuilder(_adminConnectionString) { Database = _databaseName }.ConnectionString;

        await using (var services = new ServiceCollection()
            .AddLogging()
            .AddDisputesPersistence(OwnerConnectionString, Fingerprint)
            .BuildServiceProvider())
        {
            await services.MigrateDisputesDatabaseAsync();
        }

        await ExecuteAsync(OwnerConnectionString,
            $"CREATE ROLE {_appLogin} LOGIN PASSWORD '{appPassword}' IN ROLE {DisputesDbContext.AppRole}");
        AppConnectionString = new NpgsqlConnectionStringBuilder(OwnerConnectionString)
        {
            Username = _appLogin,
            Password = appPassword,
        }.ConnectionString;

        await ExecuteAsync(OwnerConnectionString,
            $"CREATE ROLE {_relayLogin} LOGIN PASSWORD '{relayPassword}' IN ROLE {DisputesDbContext.RelayRole}");
        RelayConnectionString = new NpgsqlConnectionStringBuilder(OwnerConnectionString)
        {
            Username = _relayLogin,
            Password = relayPassword,
        }.ConnectionString;
    }

    public async ValueTask DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        if (_databaseName.Length > 0)
        {
            await ExecuteAsync(_adminConnectionString, $"DROP DATABASE IF EXISTS {_databaseName} WITH (FORCE)");
        }

        foreach (var login in new[] { _appLogin, _relayLogin }.Where(login => login.Length > 0))
        {
            await ExecuteAsync(_adminConnectionString, $"DROP ROLE IF EXISTS {login}");
        }

        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    /// <summary>
    /// The audit fingerprint key the tests use, as hex, for hosts that read it from configuration. Deliberately all
    /// zeros: it protects nothing, and must never look like a real secret to a scanner or a reader.
    /// </summary>
    public const string FingerprintKeyHex = "0000000000000000000000000000000000000000000000000000000000000000";

    /// <summary>The audit fingerprint the test contexts use, so tests can work out the expected fingerprints.</summary>
    public static AuditFingerprint Fingerprint { get; } = AuditFingerprint.FromHex(FingerprintKeyHex);

    /// <summary>
    /// An empty database of its own, for a test that must start from nothing, dropped when the result is disposed.
    /// Its connection string connects as the same owner as the shared database.
    /// </summary>
    public async Task<ScratchDatabase> CreateScratchDatabaseAsync()
    {
        var name = $"disputes_scratch_{Guid.NewGuid().ToString("N")[..12]}";
        await ExecuteAsync(_adminConnectionString, $"CREATE DATABASE {name}");
        var connectionString = new NpgsqlConnectionStringBuilder(_adminConnectionString) { Database = name }.ConnectionString;
        return new ScratchDatabase(connectionString, async () =>
        {
            NpgsqlConnection.ClearAllPools();
            await ExecuteAsync(_adminConnectionString, $"DROP DATABASE IF EXISTS {name} WITH (FORCE)");
        });
    }

    /// <summary>A new context, connected as the application (the default) or as the schema owner.</summary>
    public DisputesDbContext CreateContext(bool asOwner = false)
    {
        var options = new DbContextOptionsBuilder<DisputesDbContext>();
        PersistenceRegistration.Configure(options, asOwner ? OwnerConnectionString : AppConnectionString);
        return new DisputesDbContext(options.Options, Fingerprint);
    }

    /// <summary>Runs SQL as the application or as the owner. Throws <see cref="PostgresException"/> when refused.</summary>
    public Task ExecuteAsync(string sql, bool asOwner = false, params NpgsqlParameter[] parameters) =>
        ExecuteAsync(asOwner ? OwnerConnectionString : AppConnectionString, sql, parameters);

    /// <summary>Runs SQL as the outbox relay. Throws <see cref="PostgresException"/> when refused.</summary>
    public Task ExecuteAsRelayAsync(string sql, params NpgsqlParameter[] parameters) =>
        ExecuteAsync(RelayConnectionString, sql, parameters);

    /// <summary>Runs a query as the outbox relay and returns the first column of the first row.</summary>
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test SQL is written in the tests; values are passed as parameters.")]
    public async Task<T> ScalarAsRelayAsync<T>(string sql, params NpgsqlParameter[] parameters)
    {
        await using var connection = new NpgsqlConnection(RelayConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddRange(parameters);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>Runs a query and returns the first column of the first row.</summary>
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test SQL is written in the tests; values are passed as parameters.")]
    public async Task<T> ScalarAsync<T>(string sql, bool asOwner = false, params NpgsqlParameter[] parameters)
    {
        await using var connection = new NpgsqlConnection(asOwner ? OwnerConnectionString : AppConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddRange(parameters);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test SQL is written in the tests; identifiers are generated by the fixture.")]
    private static async Task ExecuteAsync(string connectionString, string sql, params NpgsqlParameter[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddRange(parameters);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<string> StartContainerAsync()
    {
        _container = new PostgreSqlBuilder(Image).Build();
        await _container.StartAsync();
        return _container.GetConnectionString();
    }
}

/// <summary>An empty database created for one test.</summary>
public sealed class ScratchDatabase(string connectionString, Func<Task> drop) : IAsyncDisposable
{
    public string ConnectionString { get; } = connectionString;

    public async ValueTask DisposeAsync() => await drop();
}
