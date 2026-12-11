namespace DisputePortal.Disputes.Api.Tests;

/// <summary>Settings without which the API must refuse to start, rather than run in a way that loses evidence.</summary>
public sealed class StartupTests
{
    [Fact]
    public void Outside_development_the_api_will_not_start_without_an_audit_fingerprint_key()
    {
        // A throwaway key would write fingerprints nobody could ever check, so a real environment must supply one.
        using var api = new ApiFactory { FingerprintKey = null, Environment = "Production" };

        Should.Throw<InvalidOperationException>(() => api.CreateClient())
            .Message.ShouldContain("Audit:FingerprintKey");
    }

    [Fact]
    public void In_development_the_api_starts_on_a_throwaway_key()
    {
        using var api = new ApiFactory { FingerprintKey = null, Environment = "Development" };

        Should.NotThrow(() => api.CreateClient());
    }
}
