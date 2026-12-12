using System.ComponentModel.DataAnnotations;
using DisputePortal.Contracts.Disputes;

namespace DisputePortal.Notifications.Kafka;

/// <summary>Where the service reads dispute events. Bound from the <c>Kafka</c> section; checked when it starts.</summary>
internal sealed class ConsumerOptions : IValidatableObject
{
    public const string Section = "Kafka";

    private static readonly string[] AllowedSettingPrefixes = ["security.protocol", "sasl.", "ssl."];

    [Required]
    public string BootstrapServers { get; set; } = string.Empty;

    /// <summary>The consumer group. Instances in one group share the topic's partitions; each event is handled by one.</summary>
    [Required]
    public string GroupId { get; set; } = "notifications";

    [Required]
    public string Topic { get; set; } = DisputeEventTopics.V1;

    /// <summary>Where messages this service cannot read go, with the reason, so they are kept and the rest carry on.</summary>
    [Required]
    public string DeadLetterTopic { get; set; } = DisputeEventTopics.V1 + ".notifications-dlq";

    /// <summary>Settings for connecting securely, as for the worker: security.protocol, sasl.* and ssl.* only.</summary>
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
