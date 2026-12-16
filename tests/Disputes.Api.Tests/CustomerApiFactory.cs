using System.Net.Http.Headers;
using DisputePortal.Disputes.Infrastructure.CoreBanking;
using DisputePortal.Disputes.Infrastructure.Tests;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace DisputePortal.Disputes.Api.Tests;

/// <summary>
/// Hosts the API in memory against the test database, connected as the least-privilege application login, with the
/// demo history seeded through that same login.
/// </summary>
public sealed class CustomerApiFactory(PostgresDatabase database) : WebApplicationFactory<Program>
{
    public static readonly Guid DemoClient = SimulatedCoreBanking.DemoCustomerId;

    /// <summary>A client the simulated core banking does not know, with no transactions or disputes.</summary>
    public static readonly Guid OtherClient = Guid.Parse("0193f1a2-0000-7000-8000-00000000beef");

    /// <summary>A client of the API, signed in as <paramref name="customerId"/> the way the gateway would sign them in.</summary>
    public HttpClient ClientFor(Guid customerId) => AsClient(CreateClient(), customerId);

    /// <summary>Signs an existing test client in as <paramref name="customerId"/>, for factories built from this one.</summary>
    public static HttpClient AsClient(HttpClient client, Guid customerId)
    {
        ArgumentNullException.ThrowIfNull(client);
        client.DefaultRequestHeaders.Add("X-Customer-Id", customerId.ToString());
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }

    /// <summary>A member of staff, signed in the way the gateway would sign them in.</summary>
    public HttpClient StaffFor(Guid staffId, string role, string name = "Colleague")
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add("X-Staff-Id", staffId.ToString());
        client.DefaultRequestHeaders.Add("X-Staff-Role", role);
        client.DefaultRequestHeaders.Add("X-Staff-Name", name);
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }

    /// <summary>Where this factory's API keeps documents.</summary>
    public string EvidenceDirectory { get; } = Path.Combine(Path.GetTempPath(), "dispute-portal-evidence", Guid.NewGuid().ToString("N"));

    /// <summary>The key the gateway signs identities with; null leaves it out, as in development.</summary>
    public string? SigningKeyHex { get; init; }

    /// <summary>The key before a rotation, still accepted; null when no rotation is under way.</summary>
    public string? PreviousSigningKeyHex { get; init; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        if (SigningKeyHex is not null)
        {
            builder.UseSetting(DisputePortal.BuildingBlocks.Hosting.IdentitySignature.ConfigurationKey, SigningKeyHex);
        }

        if (PreviousSigningKeyHex is not null)
        {
            builder.UseSetting(DisputePortal.BuildingBlocks.Hosting.IdentitySignature.PreviousKeyConfigurationKey, PreviousSigningKeyHex);
        }

        // The SLA sweep would act on other tests' cases; its logic is tested directly in StaffWorkTests.
        builder.UseSetting("SlaSweeper:Enabled", "false");
        builder.UseSetting("ConnectionStrings:Disputes", database.AppConnectionString);

        // Documents in a folder of this factory's own; scanning is tested on its own (ClamAvScannerTests).
        builder.UseSetting("Evidence:Directory", EvidenceDirectory);
        builder.UseSetting("Evidence:AllowUnscanned", "true");
        builder.UseSetting(DisputePortal.Disputes.Infrastructure.Persistence.AuditFingerprint.ConfigurationKey, PostgresDatabase.FingerprintKeyHex);
    }
}
