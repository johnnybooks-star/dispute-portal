using System.ComponentModel.DataAnnotations;
using DisputePortal.BuildingBlocks.Messaging;

namespace DisputePortal.Worker.Kafka;

/// <summary>The Kafka connection. Bound from the <c>Kafka</c> section; checked when the worker starts.</summary>
internal sealed class KafkaOptions : IValidatableObject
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
    /// Settings for connecting securely to a managed cluster, for example <c>security.protocol</c> and the SASL or TLS
    /// settings it needs. Nothing else is accepted (see <see cref="KafkaConnectionSettings"/>).
    /// </summary>
    public Dictionary<string, string> Settings { get; set; } = [];

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        foreach (var problem in KafkaConnectionSettings.Problems(Settings))
        {
            yield return new ValidationResult(problem, [nameof(Settings)]);
        }
    }
}
