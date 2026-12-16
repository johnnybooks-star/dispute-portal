using System.ComponentModel.DataAnnotations;

namespace DisputePortal.Notifications.Sending;

/// <summary>
/// How messages are sent to the messaging provider, under "Sending". The defaults suit production; tests shorten them.
/// </summary>
internal sealed class SendingOptions : IValidatableObject
{
    public const string Section = "Sending";

    /// <summary>The messaging provider's base address. HTTPS outside development and the compose stack.</summary>
    [Required]
    public Uri? ProviderAddress { get; set; }

    /// <summary>The key the provider expects as a bearer token. From the secret store, never from a file in the image.</summary>
    [Required]
    [MinLength(16)]
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>Messages taken from the outbox at a time.</summary>
    [Range(1, 500)]
    public int BatchSize { get; set; } = 50;

    /// <summary>How long the sender waits for new messages when the outbox is empty. A new message wakes it sooner.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>How long one call to the provider may take.</summary>
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>The wait after the first failed attempt; each further failure doubles it, up to <see cref="MaxRetryDelay"/>.</summary>
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(30);

    public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>A message not sent within this long after it was written expires instead of going out late.</summary>
    public TimeSpan GiveUpAfter { get; set; } = TimeSpan.FromHours(24);

    /// <summary>The circuit opens when this share of calls fails, over at least <see cref="MinimumThroughput"/> calls.</summary>
    [Range(0.01, 1.0)]
    public double FailureRatio { get; set; } = 0.5;

    [Range(2, 1000)]
    public int MinimumThroughput { get; set; } = 10;

    public TimeSpan SamplingDuration { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How long calls stop once the circuit opens, before the provider is tried again.</summary>
    public TimeSpan BreakDuration { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long a batch is held by the sender that took it. Long enough for every message in it to time out, so another
    /// instance never takes a message still being sent; if the sender stops, the batch becomes due again after this.
    /// </summary>
    public TimeSpan Lease => (AttemptTimeout * BatchSize) + TimeSpan.FromSeconds(30);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (ProviderAddress is { IsAbsoluteUri: false })
        {
            yield return new ValidationResult("Sending:ProviderAddress must be an absolute address.", [nameof(ProviderAddress)]);
        }

        foreach (var (name, value) in new[]
        {
            (nameof(PollInterval), PollInterval), (nameof(AttemptTimeout), AttemptTimeout), (nameof(RetryDelay), RetryDelay),
            (nameof(SamplingDuration), SamplingDuration), (nameof(BreakDuration), BreakDuration),
        })
        {
            if (value <= TimeSpan.Zero)
            {
                yield return new ValidationResult($"Sending:{name} must be positive.", [name]);
            }
        }

        if (MaxRetryDelay < RetryDelay)
        {
            yield return new ValidationResult("Sending:MaxRetryDelay must be at least Sending:RetryDelay.", [nameof(MaxRetryDelay)]);
        }

        if (GiveUpAfter <= MaxRetryDelay)
        {
            yield return new ValidationResult("Sending:GiveUpAfter must be longer than Sending:MaxRetryDelay.", [nameof(GiveUpAfter)]);
        }
    }
}
