using DisputePortal.BuildingBlocks.Hosting;

namespace DisputePortal.BuildingBlocks.Tests.Hosting;

/// <summary>
/// The gateway signs the identity it sends the API, so nothing else that reaches the API can claim to be a client or a
/// member of staff. A signature covers the identity, the request's method and path, and a time.
/// </summary>
public sealed class IdentitySignatureTests
{
    private static readonly byte[] Key = Convert.FromHexString(new string('a', 64));
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);
    private static readonly SignedIdentity Client = new("0193f1a2-5a1e-7000-8000-00000000d001", null, null, null);
    private static readonly SignedIdentity Supervisor = new(null, "0193f1a2-5a1e-7000-8000-00000000b001", "Supervisor", "Johan");

    [Fact]
    public void A_signature_verifies_for_the_same_identity_request_and_time()
    {
        var signature = IdentitySignature.Sign(Key, Now, "POST", "/api/v1/disputes", Client);

        IdentitySignature.Verify(Key, signature, Now.AddSeconds(5), "POST", "/api/v1/disputes", Client).ShouldBeTrue();
    }

    [Fact]
    public void Changing_any_part_of_the_identity_breaks_the_signature()
    {
        var signature = IdentitySignature.Sign(Key, Now, "POST", "/api/v1/staff/disputes/x/approve", Supervisor);

        IdentitySignature.Verify(Key, signature, Now, "POST", "/api/v1/staff/disputes/x/approve", Supervisor with { StaffRole = "Agent" })
            .ShouldBeFalse();
        IdentitySignature.Verify(Key, signature, Now, "POST", "/api/v1/staff/disputes/x/approve", Supervisor with { StaffId = Client.CustomerId })
            .ShouldBeFalse();
        IdentitySignature.Verify(Key, signature, Now, "POST", "/api/v1/staff/disputes/x/approve", Supervisor with { StaffName = "Mallory" })
            .ShouldBeFalse();
    }

    [Fact]
    public void A_signature_cannot_be_reused_for_another_request()
    {
        var signature = IdentitySignature.Sign(Key, Now, "GET", "/api/v1/disputes", Client);

        IdentitySignature.Verify(Key, signature, Now, "POST", "/api/v1/disputes", Client).ShouldBeFalse();
        IdentitySignature.Verify(Key, signature, Now, "GET", "/api/v1/transactions", Client).ShouldBeFalse();
    }

    [Fact]
    public void A_signature_older_than_a_minute_or_from_the_future_is_refused()
    {
        var signature = IdentitySignature.Sign(Key, Now, "GET", "/api/v1/me", Client);

        IdentitySignature.Verify(Key, signature, Now.AddSeconds(61), "GET", "/api/v1/me", Client).ShouldBeFalse();
        IdentitySignature.Verify(Key, signature, Now.AddSeconds(-61), "GET", "/api/v1/me", Client).ShouldBeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("v1")]
    [InlineData("v1.notanumber.abc")]
    [InlineData("v2.1797400000.abc")]
    [InlineData("v1.1797400000.!!!")]
    public void A_missing_or_malformed_signature_is_refused(string? signature)
    {
        IdentitySignature.Verify(Key, signature, Now, "GET", "/api/v1/me", Client).ShouldBeFalse();
    }

    [Fact]
    public void Another_key_cannot_make_a_valid_signature()
    {
        var signature = IdentitySignature.Sign(Convert.FromHexString(new string('b', 64)), Now, "GET", "/api/v1/me", Client);

        IdentitySignature.Verify(Key, signature, Now, "GET", "/api/v1/me", Client).ShouldBeFalse();
    }

    [Theory]
    [InlineData("tooshort")]
    [InlineData("zz")]
    public void A_key_that_is_not_32_bytes_of_hex_is_refused(string hex)
    {
        Should.Throw<InvalidOperationException>(() => IdentitySignature.KeyFrom(hex));
    }
}
