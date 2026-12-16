using System.ComponentModel.DataAnnotations;

namespace DisputePortal.Disputes.Infrastructure.Evidence;

/// <summary>
/// Where supporting documents are kept and how they are scanned, under "Evidence". One store is configured: an S3
/// bucket with Object Lock (AWS, or SeaweedFS in compose), or a local directory for the single-container demo.
/// </summary>
public sealed class EvidenceOptions : IValidatableObject
{
    public const string Section = "Evidence";

    /// <summary>The bucket, created with Object Lock enabled. Set this or <see cref="Directory"/>.</summary>
    public string? Bucket { get; set; }

    /// <summary>An S3-compatible endpoint, such as http://seaweedfs:8333. Empty for AWS itself.</summary>
    public Uri? ServiceUrl { get; set; }

    public string Region { get; set; } = "af-south-1";

    /// <summary>
    /// Credentials for an S3-compatible endpoint only. In AWS they are left empty and the pod's own role is used
    /// (EKS Pod Identity), so no key is ever stored.
    /// </summary>
    public string? AccessKey { get; set; }

    public string? SecretKey { get; set; }

    /// <summary>How long each document is locked against change and deletion, in compliance mode. Seven years by default.</summary>
    [Range(1, 36_500)]
    public int RetentionDays { get; set; } = 2557;

    /// <summary>A local directory, for the single-container demo only. Write-once by file mode, not by Object Lock.</summary>
    public string? Directory { get; set; }

    /// <summary>The ClamAV daemon as host:port. Required unless <see cref="AllowUnscanned"/> is set.</summary>
    public string? ClamAv { get; set; }

    /// <summary>
    /// Keeps documents without a malware scan when no scanner is configured. For local environments only; the Helm
    /// chart never sets it. Staff see such documents marked as not checked.
    /// </summary>
    public bool AllowUnscanned { get; set; }

    /// <summary>How long one scan or one storage call may take.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(15);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (string.IsNullOrWhiteSpace(Bucket) == string.IsNullOrWhiteSpace(Directory))
        {
            yield return new ValidationResult("Set exactly one of Evidence:Bucket and Evidence:Directory.", [nameof(Bucket), nameof(Directory)]);
        }

        if (string.IsNullOrWhiteSpace(ClamAv) && !AllowUnscanned)
        {
            yield return new ValidationResult(
                "Evidence:ClamAv is required: documents are scanned for malware before they are kept.", [nameof(ClamAv)]);
        }

        if (string.IsNullOrWhiteSpace(AccessKey) != string.IsNullOrWhiteSpace(SecretKey))
        {
            yield return new ValidationResult("Set both Evidence:AccessKey and Evidence:SecretKey, or neither.", [nameof(AccessKey)]);
        }

        if (!string.IsNullOrWhiteSpace(AccessKey) && ServiceUrl is null)
        {
            yield return new ValidationResult(
                "Evidence:AccessKey is for an S3-compatible endpoint only; in AWS the pod's own role is used.", [nameof(AccessKey)]);
        }

        if (Timeout <= TimeSpan.Zero)
        {
            yield return new ValidationResult("Evidence:Timeout must be positive.", [nameof(Timeout)]);
        }
    }
}
