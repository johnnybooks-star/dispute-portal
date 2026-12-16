using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using DisputePortal.Disputes.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DisputePortal.Disputes.Infrastructure.Evidence;

public static class EvidenceRegistration
{
    /// <summary>
    /// The document store and the malware scanner from "Evidence". The settings are checked at start-up, and a bucket
    /// without Object Lock stops the service from starting.
    /// </summary>
    public static IServiceCollection AddEvidence(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddOptions<EvidenceOptions>().Bind(configuration.GetSection(EvidenceOptions.Section)).ValidateDataAnnotations().ValidateOnStart();
        services.AddSingleton(provider => provider.GetRequiredService<IOptions<EvidenceOptions>>().Value);

        var options = configuration.GetSection(EvidenceOptions.Section).Get<EvidenceOptions>() ?? new EvidenceOptions();
        if (!string.IsNullOrWhiteSpace(options.Bucket))
        {
            services.AddSingleton<IAmazonS3>(provider => CreateClient(provider.GetRequiredService<EvidenceOptions>()));
            services.AddSingleton<S3EvidenceStore>();
            services.AddSingleton<IEvidenceStore>(provider => provider.GetRequiredService<S3EvidenceStore>());
            services.AddHostedService<EvidenceBucketCheck>();
        }
        else
        {
            services.AddSingleton<IEvidenceStore, FileSystemEvidenceStore>();
        }

        if (string.IsNullOrWhiteSpace(options.ClamAv))
        {
            services.AddSingleton<IMalwareScanner, NoMalwareScanner>();
        }
        else
        {
            services.AddSingleton<IMalwareScanner, ClamAvScanner>();
        }

        services.AddScoped<DisputeEvidence>();
        return services;
    }

    internal static AmazonS3Client CreateClient(EvidenceOptions options)
    {
        var config = new AmazonS3Config
        {
            Timeout = options.Timeout,
            MaxErrorRetry = 2,

            // Checksums only where S3 requires them, and those this service sets itself (the SHA-256 on each put), so
            // an S3-compatible store is not sent algorithms it may not support.
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
        };

        if (options.ServiceUrl is { } endpoint)
        {
            config.ServiceURL = endpoint.ToString();
            config.ForcePathStyle = true;
            config.AuthenticationRegion = options.Region;
        }
        else
        {
            config.RegionEndpoint = RegionEndpoint.GetBySystemName(options.Region);
        }

        // In AWS: the pod's own role through the default chain (EKS Pod Identity). Elsewhere: the configured keys.
        return string.IsNullOrWhiteSpace(options.AccessKey)
            ? new AmazonS3Client(config)
            : new AmazonS3Client(new BasicAWSCredentials(options.AccessKey, options.SecretKey), config);
    }
}

/// <summary>
/// At start-up, refuses to run against a bucket without Object Lock: documents must never be kept where they could be
/// changed or deleted. If the store doesn't answer, the service starts anyway and uploads wait for it.
/// </summary>
internal sealed partial class EvidenceBucketCheck(S3EvidenceStore store, EvidenceOptions options, ILogger<EvidenceBucketCheck> logger)
    : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        bool locked;
        try
        {
            locked = await store.IsLockedAsync(cancellationToken);
        }
        catch (EvidenceStoreUnavailableException e)
        {
            LogUnreachable(logger, options.Bucket!, e);
            return;
        }

        if (!locked)
        {
            throw new InvalidOperationException(
                $"The evidence bucket '{options.Bucket}' does not have Object Lock enabled. Documents must be kept write-once.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not check Object Lock on evidence bucket {Bucket}; uploads will wait for the store")]
    private static partial void LogUnreachable(ILogger logger, string bucket, Exception exception);
}
