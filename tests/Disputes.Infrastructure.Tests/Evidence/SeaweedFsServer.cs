using System.Text;
using Amazon.S3;
using Amazon.S3.Model;
using DisputePortal.Disputes.Infrastructure.Evidence;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;

namespace DisputePortal.Disputes.Infrastructure.Tests.Evidence;

/// <summary>
/// SeaweedFS as the compose stack runs it: an S3 endpoint with an admin identity for setting up buckets and an "api"
/// identity that may only read and write the evidence bucket, which has Object Lock enabled.
/// </summary>
/// <remarks>
/// CI starts the same pinned image as docker compose. To run against another S3-compatible store with Object Lock,
/// set TEST_S3_URL, TEST_S3_ADMIN_KEY, TEST_S3_ADMIN_SECRET, TEST_S3_API_KEY and TEST_S3_API_SECRET.
/// </remarks>
public sealed class SeaweedFsServer : IAsyncLifetime
{
    // Keep in step with docker-compose.yml.
    private const string Image = "chrislusf/seaweedfs:4.58@sha256:f26673b1a6c7545d8b68f70513ebe07b71d2c5d1173357039e5b679bcb5ea168";

    public const string Bucket = "dispute-portal-evidence";

    private IContainer? _container;

    public Uri Url { get; private set; } = null!;

    public string AdminKey { get; private set; } = string.Empty;

    public string AdminSecret { get; private set; } = string.Empty;

    public string ApiKey { get; private set; } = string.Empty;

    public string ApiSecret { get; private set; } = string.Empty;

    /// <summary>A login that may read documents but not the bucket's lock setting: a misconfigured role.</summary>
    public string ReaderKey { get; private set; } = string.Empty;

    public string ReaderSecret { get; private set; } = string.Empty;

    /// <summary>The settings the API would run with against this store.</summary>
    public EvidenceOptions ApiOptions(string bucket = Bucket, int retentionDays = 1) => new()
    {
        Bucket = bucket,
        ServiceUrl = Url,
        AccessKey = ApiKey,
        SecretKey = ApiSecret,
        RetentionDays = retentionDays,
        AllowUnscanned = true,
    };

    /// <summary>The API's settings, but signed in as the reader, which may not read the bucket's lock setting.</summary>
    public EvidenceOptions ReaderOptions()
    {
        var options = ApiOptions();
        options.AccessKey = ReaderKey;
        options.SecretKey = ReaderSecret;
        return options;
    }

    /// <summary>A client with the admin identity, for arranging and for trying what the store must refuse.</summary>
    public AmazonS3Client Admin() => EvidenceRegistration.CreateClient(new EvidenceOptions
    {
        Bucket = Bucket, ServiceUrl = Url, AccessKey = AdminKey, SecretKey = AdminSecret, AllowUnscanned = true,
    });

    public async ValueTask InitializeAsync()
    {
        if (Environment.GetEnvironmentVariable("TEST_S3_URL") is { Length: > 0 } url)
        {
            Url = new Uri(url);
            AdminKey = Environment.GetEnvironmentVariable("TEST_S3_ADMIN_KEY") ?? string.Empty;
            AdminSecret = Environment.GetEnvironmentVariable("TEST_S3_ADMIN_SECRET") ?? string.Empty;
            ApiKey = Environment.GetEnvironmentVariable("TEST_S3_API_KEY") ?? string.Empty;
            ApiSecret = Environment.GetEnvironmentVariable("TEST_S3_API_SECRET") ?? string.Empty;
            ReaderKey = Environment.GetEnvironmentVariable("TEST_S3_READER_KEY") ?? string.Empty;
            ReaderSecret = Environment.GetEnvironmentVariable("TEST_S3_READER_SECRET") ?? string.Empty;
        }
        else
        {
            AdminKey = "admin-" + Guid.NewGuid().ToString("N")[..12];
            AdminSecret = Guid.NewGuid().ToString("N");
            ApiKey = "api-" + Guid.NewGuid().ToString("N")[..12];
            ApiSecret = Guid.NewGuid().ToString("N");
            ReaderKey = "reader-" + Guid.NewGuid().ToString("N")[..12];
            ReaderSecret = Guid.NewGuid().ToString("N");
            var identities = $$"""
                {
                  "identities": [
                    { "name": "admin", "credentials": [ { "accessKey": "{{AdminKey}}", "secretKey": "{{AdminSecret}}" } ], "actions": [ "Admin" ] },
                    { "name": "api", "credentials": [ { "accessKey": "{{ApiKey}}", "secretKey": "{{ApiSecret}}" } ],
                      "actions": [ "Read:{{Bucket}}", "Write:{{Bucket}}", "PutObjectRetention:{{Bucket}}", "GetBucketObjectLockConfiguration:{{Bucket}}",
                                   "Read:unlocked-{{Bucket}}", "Write:unlocked-{{Bucket}}", "PutObjectRetention:unlocked-{{Bucket}}",
                                   "GetBucketObjectLockConfiguration:unlocked-{{Bucket}}" ] },
                    { "name": "reader", "credentials": [ { "accessKey": "{{ReaderKey}}", "secretKey": "{{ReaderSecret}}" } ],
                      "actions": [ "Read:{{Bucket}}" ] }
                  ]
                }
                """;
            _container = new ContainerBuilder(Image)
                .WithResourceMapping(Encoding.UTF8.GetBytes(identities), FilePath.Of("/etc/seaweedfs/s3.json"), 0, 0, UnixFileModes.UserRead | UnixFileModes.GroupRead | UnixFileModes.OtherRead)
                .WithCommand("server", "-s3", "-s3.config=/etc/seaweedfs/s3.json", "-volume.max=4", "-master.volumeSizeLimitMB=64")
                .WithPortBinding(8333, assignRandomHostPort: true)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request.ForPort(8333).ForPath("/healthz")))
                .Build();
            await _container.StartAsync();
            Url = new Uri($"http://{_container.Hostname}:{_container.GetMappedPublicPort(8333)}");
        }

        using var admin = Admin();
        await CreateBucketAsync(admin, Bucket, objectLock: true);

        // A bucket without Object Lock, for proving the service refuses to start against one.
        await CreateBucketAsync(admin, "unlocked-" + Bucket, objectLock: false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    private static async Task CreateBucketAsync(AmazonS3Client admin, string bucket, bool objectLock)
    {
        try
        {
            await admin.PutBucketAsync(new PutBucketRequest { BucketName = bucket, ObjectLockEnabledForBucket = objectLock });
        }
        catch (AmazonS3Exception e) when (e.ErrorCode is "BucketAlreadyOwnedByYou" or "BucketAlreadyExists")
        {
            // A store reused between runs.
        }
    }
}
