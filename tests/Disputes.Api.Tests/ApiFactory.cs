using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace DisputePortal.Disputes.Api.Tests;

/// <summary>
/// Hosts the API in memory with a database connection string that points at a closed port, so PostgreSQL is
/// "down" for every test unless a test supplies a real database.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    public const string UnreachableDatabase =
        "Host=127.0.0.1;Port=1;Database=disputes;Username=disputes;Password=unused;Timeout=1";

    /// <summary>The audit fingerprint key to configure; null leaves it out, to test what happens without one.</summary>
    public string? FingerprintKey { get; init; } = DisputePortal.Disputes.Infrastructure.Tests.PostgresDatabase.FingerprintKeyHex;

    /// <summary>The hosting environment; the test host's default is Development.</summary>
    public string? Environment { get; init; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        if (Environment is not null)
        {
            builder.UseEnvironment(Environment);
        }

        // The SLA sweep would act on other tests' cases; its logic is tested directly in StaffWorkTests.
        builder.UseSetting("SlaSweeper:Enabled", "false");
        builder.UseSetting("ConnectionStrings:Disputes", UnreachableDatabase);

        // Documents in a folder of the test's own; scanning is tested on its own (ClamAvScannerTests).
        builder.UseSetting("Evidence:Directory", Path.Combine(Path.GetTempPath(), "dispute-portal-evidence", Guid.NewGuid().ToString("N")));
        builder.UseSetting("Evidence:AllowUnscanned", "true");
        if (FingerprintKey is not null)
        {
            builder.UseSetting(DisputePortal.Disputes.Infrastructure.Persistence.AuditFingerprint.ConfigurationKey, FingerprintKey);
        }
    }
}
