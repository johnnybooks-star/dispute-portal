using System.Security.Cryptography;
using System.Text;

namespace DisputePortal.Disputes.Infrastructure.Persistence;

/// <summary>
/// Turns free text a person wrote into the fingerprint the audit trail keeps instead: HMAC-SHA256 of
/// "{eventId}:{text}" under a secret key. The audit trail can still prove exactly what was said, because the
/// timeline's text must produce the same fingerprint, but only someone with the key can check it.
/// </summary>
/// <remarks>
/// A plain hash would let anyone who reads the audit table test a guess, such as a phone number, against it. With a
/// key they cannot. When the text's retention period ends, destroying the key makes every fingerprint permanently
/// unlinkable to any text (crypto-shredding), without touching the append-only table. The event id salts each
/// fingerprint, so the same words in two events give different values.
/// </remarks>
public sealed class AuditFingerprint
{
    /// <summary>The setting that holds the key: 32 bytes or more, written as hex (openssl rand -hex 32).</summary>
    public const string ConfigurationKey = "Audit:FingerprintKey";

    private const int MinimumKeyBytes = 32;

    private readonly byte[] _key;

    public AuditFingerprint(ReadOnlySpan<byte> key)
    {
        if (key.Length < MinimumKeyBytes)
        {
            throw new ArgumentException($"The audit fingerprint key must be at least {MinimumKeyBytes} bytes.", nameof(key));
        }

        _key = key.ToArray();
    }

    /// <summary>The key from its hex form, as stored in configuration.</summary>
    public static AuditFingerprint FromHex(string hex)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hex);
        try
        {
            return new AuditFingerprint(Convert.FromHexString(hex.Trim()));
        }
        catch (FormatException exception)
        {
            throw new ArgumentException("The audit fingerprint key must be written as hex.", nameof(hex), exception);
        }
    }

    /// <summary>
    /// A random key that lives only as long as the process: for local development and design-time tooling, where no
    /// fingerprint needs to be checked later.
    /// </summary>
    public static AuditFingerprint Ephemeral() => new(RandomNumberGenerator.GetBytes(MinimumKeyBytes));

    /// <summary>"hmac-sha256:" and the lower-case hex HMAC of "{eventId}:{text}" in UTF-8.</summary>
    public string Of(Guid eventId, string text) =>
        "hmac-sha256:" + Convert.ToHexStringLower(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes($"{eventId}:{text}")));
}
