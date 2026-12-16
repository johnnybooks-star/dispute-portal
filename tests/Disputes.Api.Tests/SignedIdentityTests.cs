using System.Net;
using DisputePortal.BuildingBlocks.Hosting;
using DisputePortal.Disputes.Infrastructure.Tests;

namespace DisputePortal.Disputes.Api.Tests;

/// <summary>
/// With a signing key, the API believes identity headers only when the gateway signed them for this request, so
/// nothing else that reaches the API can claim to be a client or a member of staff.
/// </summary>
public sealed class SignedIdentityTests(PostgresDatabase database) : IAsyncLifetime
{
    private const string KeyHex = "7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a7a";
    private static readonly string Client = CustomerApiFactory.DemoClient.ToString();
    private static readonly string Johan = TestDisputes.SupervisorJohan.ToString();

    private readonly CustomerApiFactory _api = new(database) { SigningKeyHex = KeyHex };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    [Fact]
    public async Task A_client_identity_without_the_gateway_s_signature_is_refused()
    {
        (await SendAsync("/api/v1/me", customer: Client, signature: null)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_client_identity_signed_by_the_gateway_for_this_request_is_accepted()
    {
        var signature = IdentitySignature.Sign(Key, DateTimeOffset.UtcNow, "GET", "/api/v1/me", new(Client, null, null, null));

        (await SendAsync("/api/v1/me", customer: Client, signature)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_signature_made_for_another_client_or_request_is_refused()
    {
        var otherClient = IdentitySignature.Sign(Key, DateTimeOffset.UtcNow, "GET", "/api/v1/me", new(Guid.CreateVersion7().ToString(), null, null, null));
        var otherRequest = IdentitySignature.Sign(Key, DateTimeOffset.UtcNow, "GET", "/api/v1/transactions", new(Client, null, null, null));

        (await SendAsync("/api/v1/me", customer: Client, otherClient)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await SendAsync("/api/v1/me", customer: Client, otherRequest)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_staff_member_cannot_raise_their_own_role()
    {
        var asAgent = IdentitySignature.Sign(Key, DateTimeOffset.UtcNow, "GET", "/api/v1/staff/me", new(null, Johan, "Agent", "Johan"));

        (await SendAsync("/api/v1/staff/me", staff: (Johan, "Agent"), signature: asAgent)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await SendAsync("/api/v1/staff/me", staff: (Johan, "Supervisor"), signature: asAgent)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task During_a_rotation_the_previous_key_is_still_accepted_and_no_other()
    {
        const string previousHex = "6b6b6b6b6b6b6b6b6b6b6b6b6b6b6b6b6b6b6b6b6b6b6b6b6b6b6b6b6b6b6b6b";
        await using var rotating = new CustomerApiFactory(database) { SigningKeyHex = KeyHex, PreviousSigningKeyHex = previousHex };
        var client = rotating.CreateClient();

        async Task<HttpStatusCode> SignedWith(string hex)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/me");
            request.Headers.Add("X-Customer-Id", Client);
            request.Headers.Add(IdentitySignature.Header, IdentitySignature.Sign(
                Convert.FromHexString(hex), DateTimeOffset.UtcNow, "GET", "/api/v1/me", new(Client, null, null, null)));
            return (await client.SendAsync(request, Token)).StatusCode;
        }

        (await SignedWith(KeyHex)).ShouldBe(HttpStatusCode.OK);
        (await SignedWith(previousHex)).ShouldBe(HttpStatusCode.OK);
        (await SignedWith(new string('9', 64))).ShouldBe(HttpStatusCode.Unauthorized);
    }

    private static byte[] Key => Convert.FromHexString(KeyHex);

    private async Task<HttpResponseMessage> SendAsync(
        string path, string? customer = null, string? signature = null, (string Id, string Role)? staff = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (customer is not null)
        {
            request.Headers.Add("X-Customer-Id", customer);
        }

        if (staff is { } member)
        {
            request.Headers.Add("X-Staff-Id", member.Id);
            request.Headers.Add("X-Staff-Role", member.Role);
            request.Headers.Add("X-Staff-Name", "Johan");
        }

        if (signature is not null)
        {
            request.Headers.Add(IdentitySignature.Header, signature);
        }

        return await _api.CreateClient().SendAsync(request, Token);
    }
}
