using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace DisputePortal.BuildingBlocks.Hosting;

/// <summary>The identity the gateway asserts for one request: a client, or a member of staff with a role.</summary>
public sealed record SignedIdentity(string? CustomerId, string? StaffId, string? StaffRole, string? StaffName);

/// <summary>
/// An HMAC-SHA256 signature the gateway puts on the identity headers it sends the API, which the API checks. Without
/// it, anything that reached the API directly (a misconfigured network, a compromised pod) could claim to be any
/// client or a supervisor; network policies are the first line, this is the second.
/// </summary>
/// <remarks>
/// The signature covers the identity, the request's method and path, and the time it was made, so it can't be moved
/// to another identity or request, and expires after a minute. Header format: <c>v1.{unix seconds}.{base64url}</c>.
/// The key is shared by the gateway and the API only, as 32 or more random bytes in hex.
/// </remarks>
public static class IdentitySignature
{
    public const string Header = "X-Identity-Signature";
    public const string ConfigurationKey = "IdentitySigning:Key";

    /// <summary>The key before the last rotation, still accepted by the API while the gateways restart with the new one.</summary>
    public const string PreviousKeyConfigurationKey = "IdentitySigning:PreviousKey";

    /// <summary>How old a signature may be, and how far ahead of the API's clock, allowing for clock differences.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(60);

    private const string Version = "v1";

    /// <summary>Reads the key from its hex form. A key that is set but unusable stops the service starting.</summary>
    public static byte[] KeyFrom(string hex)
    {
        byte[] key;
        try
        {
            key = Convert.FromHexString(hex);
        }
        catch (FormatException)
        {
            throw new InvalidOperationException($"{ConfigurationKey} must be hex.");
        }

        return key.Length >= 32 ? key : throw new InvalidOperationException($"{ConfigurationKey} must be at least 32 bytes.");
    }

    public static string Sign(byte[] key, DateTimeOffset at, string method, string path, SignedIdentity identity)
    {
        var seconds = at.ToUnixTimeSeconds();
        return $"{Version}.{seconds.ToString(CultureInfo.InvariantCulture)}.{Base64Url(Mac(key, seconds, method, path, identity))}";
    }

    public static bool Verify(byte[] key, string? signature, DateTimeOffset now, string method, string path, SignedIdentity identity)
    {
        var parts = signature?.Split('.');
        if (parts is not [Version, var secondsText, var macText]
            || !long.TryParse(secondsText, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
        {
            return false;
        }

        var age = now - DateTimeOffset.FromUnixTimeSeconds(seconds);
        if (age > MaxAge || age < -MaxAge)
        {
            return false;
        }

        byte[] given;
        try
        {
            given = Convert.FromBase64String(macText.Replace('-', '+').Replace('_', '/') + new string('=', (4 - (macText.Length % 4)) % 4));
        }
        catch (FormatException)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(given, Mac(key, seconds, method, path, identity));
    }

    // One line per field, so no value can be shifted into its neighbour; the gateway never sends a control character.
    private static byte[] Mac(byte[] key, long seconds, string method, string path, SignedIdentity identity) =>
        HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(string.Join('\n',
            Version,
            seconds.ToString(CultureInfo.InvariantCulture),
            method.ToUpperInvariant(),
            path,
            identity.CustomerId ?? string.Empty,
            identity.StaffId ?? string.Empty,
            identity.StaffRole ?? string.Empty,
            identity.StaffName ?? string.Empty)));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
