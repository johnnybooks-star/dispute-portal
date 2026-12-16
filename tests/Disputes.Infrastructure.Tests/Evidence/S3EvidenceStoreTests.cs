using System.Security.Cryptography;
using Amazon.S3;
using Amazon.S3.Model;
using DisputePortal.Disputes.Application;
using DisputePortal.Disputes.Domain;
using DisputePortal.Disputes.Infrastructure.Evidence;
using Microsoft.Extensions.Logging.Abstractions;

namespace DisputePortal.Disputes.Infrastructure.Tests.Evidence;

/// <summary>
/// The S3 store against SeaweedFS with Object Lock, as the API's own least-privilege identity: a document comes back
/// exactly as stored, is locked in compliance mode, and can't be deleted even by the store's administrator; and the
/// service refuses to start against a bucket without Object Lock.
/// </summary>
public sealed class S3EvidenceStoreTests(SeaweedFsServer s3) : IClassFixture<SeaweedFsServer>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_document_comes_back_exactly_as_it_was_stored()
    {
        var (file, content) = NewDocument();
        using var client = EvidenceRegistration.CreateClient(s3.ApiOptions());
        var store = new S3EvidenceStore(client, s3.ApiOptions(), TimeProvider.System);

        await store.PutAsync(file, content, Token);

        (await store.GetAsync(file, Token)).ShouldBe(content);
    }

    [Fact]
    public async Task A_larger_object_put_in_a_document_s_place_is_refused_without_reading_it_all()
    {
        // Object Lock keeps the original, but a new version can still be put at the same key. Whatever is there, the
        // service reads no more than the document's recorded size, and refuses anything that isn't that size.
        var (file, content) = NewDocument();
        using var client = EvidenceRegistration.CreateClient(s3.ApiOptions());
        var store = new S3EvidenceStore(client, s3.ApiOptions(), TimeProvider.System);
        await store.PutAsync(file, content, Token);
        using var admin = s3.Admin();
        await admin.PutObjectAsync(new PutObjectRequest
        {
            BucketName = SeaweedFsServer.Bucket,
            Key = file.ObjectKey,
            InputStream = new MemoryStream(new byte[content.Length * 1000]),
            UseChunkEncoding = false,
        }, Token);

        await Should.ThrowAsync<EvidenceIntegrityException>(() => store.GetAsync(file, Token));
    }

    [Fact]
    public async Task A_document_is_locked_in_compliance_mode_and_not_even_the_administrator_can_delete_it()
    {
        var (file, content) = NewDocument();
        using var client = EvidenceRegistration.CreateClient(s3.ApiOptions());
        await new S3EvidenceStore(client, s3.ApiOptions(retentionDays: 1), TimeProvider.System).PutAsync(file, content, Token);

        using var admin = s3.Admin();
        var retention = await admin.GetObjectRetentionAsync(new GetObjectRetentionRequest { BucketName = SeaweedFsServer.Bucket, Key = file.ObjectKey }, Token);
        retention.Retention.Mode.ShouldBe(ObjectLockRetentionMode.Compliance);
        retention.Retention.RetainUntilDate!.Value.ShouldBeGreaterThan(DateTime.UtcNow.AddHours(23));

        var version = (await admin.GetObjectMetadataAsync(SeaweedFsServer.Bucket, file.ObjectKey, Token)).VersionId;
        await Should.ThrowAsync<AmazonS3Exception>(() => admin.DeleteObjectAsync(new DeleteObjectRequest
        {
            BucketName = SeaweedFsServer.Bucket, Key = file.ObjectKey, VersionId = version, BypassGovernanceRetention = true,
        }, Token));

        // Still there, byte for byte.
        using var stored = await admin.GetObjectAsync(new GetObjectRequest { BucketName = SeaweedFsServer.Bucket, Key = file.ObjectKey, VersionId = version }, Token);
        using var copy = new MemoryStream();
        await stored.ResponseStream.CopyToAsync(copy, Token);
        copy.ToArray().ShouldBe(content);
    }

    [Fact]
    public async Task The_service_runs_against_a_bucket_with_object_lock()
    {
        using var client = EvidenceRegistration.CreateClient(s3.ApiOptions());
        var store = new S3EvidenceStore(client, s3.ApiOptions(), TimeProvider.System);

        await new EvidenceBucketCheck(store, s3.ApiOptions(), NullLogger<EvidenceBucketCheck>.Instance).StartAsync(Token);
    }

    [Fact]
    public async Task The_service_refuses_to_start_against_a_bucket_without_object_lock()
    {
        var options = s3.ApiOptions(bucket: "unlocked-" + SeaweedFsServer.Bucket);
        using var client = EvidenceRegistration.CreateClient(options);
        var store = new S3EvidenceStore(client, options, TimeProvider.System);

        var refused = await Should.ThrowAsync<InvalidOperationException>(() =>
            new EvidenceBucketCheck(store, options, NullLogger<EvidenceBucketCheck>.Instance).StartAsync(Token));
        refused.Message.ShouldContain("Object Lock");
    }

    [Fact]
    public async Task The_service_refuses_to_start_when_it_may_not_read_the_bucket_s_lock_setting()
    {
        // A refused permission is a misconfiguration, not an outage: waiting for it would only hide it until the first
        // client's upload failed.
        var options = s3.ReaderOptions();
        using var client = EvidenceRegistration.CreateClient(options);
        var store = new S3EvidenceStore(client, options, TimeProvider.System);

        var refused = await Should.ThrowAsync<InvalidOperationException>(() =>
            new EvidenceBucketCheck(store, options, NullLogger<EvidenceBucketCheck>.Instance).StartAsync(Token));
        refused.Message.ShouldContain("not allowed");
    }

    [Fact]
    public async Task A_store_that_does_not_answer_is_reported_as_unavailable_not_as_a_crash()
    {
        var options = s3.ApiOptions();
        options.ServiceUrl = new Uri("http://127.0.0.1:9");
        options.Timeout = TimeSpan.FromSeconds(2);
        using var client = EvidenceRegistration.CreateClient(options);
        var (file, content) = NewDocument();

        await Should.ThrowAsync<EvidenceStoreUnavailableException>(() =>
            new S3EvidenceStore(client, options, TimeProvider.System).PutAsync(file, content, Token));
    }

    private static (EvidenceFile File, byte[] Content) NewDocument()
    {
        var content = new byte[150_000];
        RandomNumberGenerator.Fill(content);
        content[0] = 0x25; // "%PDF-" so the record is a believable PDF; the store does not care what it holds.
        var dispute = TestDisputes.New();
        var file = dispute.AddEvidence(
            new EvidenceUpload("statement.pdf", EvidenceRules.Pdf, content.Length, Convert.ToHexStringLower(SHA256.HashData(content)), MalwareScan.Clean),
            DateTimeOffset.UtcNow);
        return (file, content);
    }
}
