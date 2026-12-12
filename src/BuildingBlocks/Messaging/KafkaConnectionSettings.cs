namespace DisputePortal.BuildingBlocks.Messaging;

/// <summary>
/// The librdkafka settings an environment may add to a Kafka client: how to connect securely, and nothing else.
/// Delivery, partitioning and commits are fixed in code, so a setting that could change them is refused at start-up,
/// as is one that would load a native library, run a command or turn off checking the broker's certificate name.
/// </summary>
public static class KafkaConnectionSettings
{
    private static readonly string[] AllowedPrefixes = ["security.protocol", "sasl.", "ssl."];

    // Inside the allowed prefixes, but not about connecting: they load code or run a program.
    private static readonly HashSet<string> Refused = new(StringComparer.Ordinal)
    {
        "ssl.engine.location",
        "ssl.engine.id",
        "ssl.providers",
        "sasl.kerberos.kinit.cmd",
    };

    /// <summary>Why each refused setting is refused, ready to report as <c>Kafka:Settings:key</c>.</summary>
    public static IEnumerable<string> Problems(IReadOnlyDictionary<string, string> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        foreach (var (key, value) in settings)
        {
            if (!AllowedPrefixes.Any(prefix => key.StartsWith(prefix, StringComparison.Ordinal)))
            {
                yield return $"Kafka:Settings:{key} is not allowed. Only security.protocol, sasl.* and ssl.* may be set by configuration.";
            }
            else if (Refused.Contains(key))
            {
                yield return $"Kafka:Settings:{key} is not allowed: it loads code or runs a program.";
            }
            else if (key == "ssl.endpoint.identification.algorithm" && !string.Equals(value, "https", StringComparison.OrdinalIgnoreCase))
            {
                yield return $"Kafka:Settings:{key} must stay https, so the broker's certificate is checked against its name.";
            }
        }
    }
}
