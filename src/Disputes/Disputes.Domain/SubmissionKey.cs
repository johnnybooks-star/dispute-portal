namespace DisputePortal.Disputes.Domain;

/// <summary>
/// The Idempotency-Key a client sent when lodging a dispute, with a fingerprint of the request it came with. A retry
/// with the same key and the same request gets the dispute the first attempt created; the same key with a different
/// request is refused, because it is a mistake, not a retry.
/// </summary>
public sealed record SubmissionKey
{
    /// <param name="key">16 to 64 letters, digits, hyphens or underscores. A UUID fits.</param>
    /// <param name="requestFingerprint">The request's SHA-256, as 64 lower-case hexadecimal characters.</param>
    public SubmissionKey(string key, string requestFingerprint)
    {
        if (!IsValidKey(key))
        {
            throw new ArgumentException("A submission key is 16 to 64 letters, digits, hyphens or underscores.", nameof(key));
        }

        if (requestFingerprint is not { Length: 64 } || !requestFingerprint.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f'))
        {
            throw new ArgumentException("A request fingerprint is a SHA-256 in lower-case hexadecimal.", nameof(requestFingerprint));
        }

        Key = key;
        RequestFingerprint = requestFingerprint;
    }

    public string Key { get; }

    public string RequestFingerprint { get; }

    /// <summary>
    /// Whether a client's key has an accepted shape. Long enough that a client generating keys at random will not
    /// repeat one by chance, short and plain enough to index and to log safely.
    /// </summary>
    public static bool IsValidKey(string? key) =>
        key is { Length: >= 16 and <= 64 } && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}
