using System.Net.Http.Json;
using DisputePortal.BuildingBlocks.Hosting;

namespace DisputePortal.Gateway.Tests;

/// <summary>The gateway signs the identity it sends the API, and a signature from the browser never gets through.</summary>
public sealed class SignedIdentityTests
{
    private const string Client = "0193f1a2-5a1e-7000-8000-00000000d001";

    [Fact]
    public async Task The_api_receives_the_client_s_identity_signed_for_this_request()
    {
        await using var api = await FakeApi.StartAsync();
        await using var gateway = new GatewayFactory { ApiAddress = api.Address, DemoCustomerId = Client };

        using var request = new HttpRequestMessage(HttpMethod.Get, FakeApi.HeadersPath);
        request.Headers.Add(IdentitySignature.Header, "v1.0.forged");
        var response = await gateway.CreateClient().SendAsync(request, TestContext.Current.CancellationToken);
        var headers = (await response.Content.ReadFromJsonAsync<Dictionary<string, string>>(TestContext.Current.CancellationToken))!;

        var signature = headers[IdentitySignature.Header.ToLowerInvariant()];
        signature.ShouldNotBe("v1.0.forged");
        IdentitySignature.Verify(
            Convert.FromHexString(GatewayFactory.SigningKeyHex), signature, DateTimeOffset.UtcNow, "GET", FakeApi.HeadersPath,
            new SignedIdentity(Client, null, null, null)).ShouldBeTrue();
    }

    [Fact]
    public async Task Outside_development_the_gateway_will_not_start_without_a_signing_key()
    {
        await using var gateway = new GatewayFactory { Settings = new() { [IdentitySignature.ConfigurationKey] = "" } };

        Should.Throw<InvalidOperationException>(() => gateway.CreateClient()).Message.ShouldContain(IdentitySignature.ConfigurationKey);
    }
}
