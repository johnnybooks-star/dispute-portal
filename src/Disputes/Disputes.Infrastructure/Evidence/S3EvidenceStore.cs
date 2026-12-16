using System.Net;
using System.Runtime.InteropServices;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using DisputePortal.Disputes.Application;
using DisputePortal.Disputes.Domain;

namespace DisputePortal.Disputes.Infrastructure.Evidence;

/// <summary>
/// Documents in an S3 bucket with Object Lock. Each is written once, with its SHA-256 for the store to check on
/// arrival, and locked in compliance mode for <see cref="EvidenceOptions.RetentionDays"/>: nobody can change or delete
/// that version before then, the bank's own administrators included. The service needs only to put objects, set their
/// retention as it puts them, read them, and read the bucket's lock setting; never to delete.
/// </summary>
internal sealed class S3EvidenceStore(IAmazonS3 s3, EvidenceOptions options, TimeProvider clock) : IEvidenceStore
{
    public async Task PutAsync(EvidenceFile file, ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        // The document's own bytes, not a copy of them: an upload holds one copy in memory, not several.
        using var body = MemoryMarshal.TryGetArray(content, out var array)
            ? new MemoryStream(array.Array!, array.Offset, array.Count, writable: false)
            : new MemoryStream(content.ToArray(), writable: false);
        var request = new PutObjectRequest
        {
            BucketName = options.Bucket,
            Key = file.ObjectKey,
            InputStream = body,
            ContentType = file.ContentType,

            // The store recomputes the SHA-256 and refuses the object if it differs from what the API checked.
            ChecksumAlgorithm = ChecksumAlgorithm.SHA256,
            ChecksumSHA256 = Convert.ToBase64String(Convert.FromHexString(file.Sha256)),
            ObjectLockMode = ObjectLockMode.Compliance,
            ObjectLockRetainUntilDate = clock.GetUtcNow().AddDays(options.RetentionDays).UtcDateTime,

            // A plain body with a checksum header, which every S3-compatible store accepts, rather than the chunked
            // encoding with trailing checksums the SDK may otherwise choose.
            UseChunkEncoding = false,
        };

        await CallAsync(() => s3.PutObjectAsync(request, cancellationToken));
    }

    public async Task<byte[]> GetAsync(EvidenceFile file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        try
        {
            using var response = await CallAsync(() => s3.GetObjectAsync(options.Bucket, file.ObjectKey, cancellationToken));

            // Never more than the document was: one byte past its recorded size already means it isn't the same file,
            // so whatever is in the bucket can't make the service read an unbounded amount.
            var content = new byte[checked((int)file.SizeBytes)];
            var total = 0;
            int read;
            while (total < content.Length
                && (read = await response.ResponseStream.ReadAsync(content.AsMemory(total), cancellationToken)) > 0)
            {
                total += read;
            }

            var more = new byte[1];
            if (total != content.Length || await response.ResponseStream.ReadAsync(more, cancellationToken) > 0)
            {
                throw new EvidenceIntegrityException($"Document {file.Id} in the bucket is not the size recorded for it.");
            }

            return content;
        }
        catch (EvidenceStoreUnavailableException e) when (e.InnerException is AmazonS3Exception { StatusCode: HttpStatusCode.NotFound })
        {
            throw new EvidenceIntegrityException($"Document {file.Id} is recorded but not in the bucket.", e);
        }
    }

    /// <summary>
    /// Whether the bucket has Object Lock. S3 answers a bucket without it with a 404 rather than an empty setting, so
    /// that answer means "not locked", never "unreachable". A refused permission is a misconfiguration that waiting
    /// won't fix, so it is not reported as an outage either.
    /// </summary>
    public async Task<bool> IsLockedAsync(CancellationToken cancellationToken)
    {
        try
        {
            var response = await CallAsync(() => s3.GetObjectLockConfigurationAsync(
                new GetObjectLockConfigurationRequest { BucketName = options.Bucket }, cancellationToken));
            return response.ObjectLockConfiguration?.ObjectLockEnabled == ObjectLockEnabled.Enabled;
        }
        catch (EvidenceStoreUnavailableException e) when (e.InnerException is AmazonS3Exception
            { ErrorCode: "ObjectLockConfigurationNotFoundError" })
        {
            return false;
        }
        catch (EvidenceStoreUnavailableException e) when (e.InnerException is AmazonS3Exception
            { StatusCode: HttpStatusCode.Forbidden })
        {
            throw new InvalidOperationException(
                $"The API is not allowed to read the Object Lock setting of the evidence bucket '{options.Bucket}'. " +
                "Its role needs s3:GetBucketObjectLockConfiguration on the bucket.", e);
        }
    }

    private static async Task<T> CallAsync<T>(Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (Exception e) when (e is AmazonServiceException or HttpRequestException or TaskCanceledException or IOException)
        {
            throw new EvidenceStoreUnavailableException("Document storage did not answer.", e);
        }
    }
}
