using System.ComponentModel.DataAnnotations;

namespace DisputePortal.Worker.Kafka;

/// <summary>The Kafka connection. Bound from the <c>Kafka</c> section; checked when the worker starts.</summary>
internal sealed class KafkaOptions
{
    public const string Section = "Kafka";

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
    /// Extra librdkafka settings for the environment, for example <c>security.protocol</c> and the SASL or TLS settings
    /// a managed cluster needs. The settings that guarantee delivery and order are fixed in code and cannot be
    /// overridden here.
    /// </summary>
    public Dictionary<string, string> Settings { get; set; } = [];
}
