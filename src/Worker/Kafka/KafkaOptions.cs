using System.ComponentModel.DataAnnotations;

namespace DisputePortal.Worker.Kafka;

/// <summary>The Kafka connection. Bound from the <c>Kafka</c> section; checked when the worker starts.</summary>
internal sealed class KafkaOptions : IValidatableObject
{
    public const string Section = "Kafka";

    /// <summary>
    /// The only librdkafka settings an environment may add: how to connect securely. Anything else could change how
    /// messages are delivered or partitioned, which is fixed in code, so it is refused at start-up.
    /// </summary>
    private static readonly string[] AllowedSettingPrefixes = ["security.protocol", "sasl.", "ssl."];

    /// <summary>Brokers to connect to first, for example <c>kafka:9092</c>.</summary>
    [Required]
    public string BootstrapServers { get; set; } = string.Empty;

    /// <summary>
    /// How long a message may take to be confirmed, retries included, before the attempt counts as failed and the
    /// relay's own backoff takes over.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:01", "00:05:00")]
    public TimeSpan DeliveryTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Settings for connecting securely to a managed cluster, for example <c>security.protocol</c> and the SASL or TLS
    /// settings it needs. Nothing else is accepted (see <see cref="AllowedSettingPrefixes"/>).
    /// </summary>
    public Dictionary<string, string> Settings { get; set; } = [];

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        foreach (var key in Settings.Keys.Where(key => !AllowedSettingPrefixes.Any(prefix => key.StartsWith(prefix, StringComparison.Ordinal))))
        {
            yield return new ValidationResult(
                $"Kafka:Settings:{key} is not allowed. Only security.protocol, sasl.* and ssl.* may be set by configuration.",
                [nameof(Settings)]);
        }
    }
}
