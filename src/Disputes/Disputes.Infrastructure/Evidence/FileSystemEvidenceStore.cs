using DisputePortal.Disputes.Application;
using DisputePortal.Disputes.Domain;

namespace DisputePortal.Disputes.Infrastructure.Evidence;

/// <summary>
/// Documents in a local directory, for the single-container demo, which has no object store. Each file is created
/// once (never overwritten) and marked read-only. That stops accidents, not an administrator: production uses
/// <see cref="S3EvidenceStore"/> with Object Lock.
/// </summary>
internal sealed class FileSystemEvidenceStore(EvidenceOptions options) : IEvidenceStore
{
    public async Task PutAsync(EvidenceFile file, ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        var path = PathOf(file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            await stream.WriteAsync(content, cancellationToken);
        }

        File.SetAttributes(path, FileAttributes.ReadOnly);
    }

    public async Task<byte[]> GetAsync(EvidenceFile file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        var path = PathOf(file);
        return File.Exists(path)
            ? await File.ReadAllBytesAsync(path, cancellationToken)
            : throw new EvidenceIntegrityException($"Document {file.Id} is recorded but not on disk.");
    }

    // The key is two ids in hex (EvidenceFile.KeyFor), so it is always a safe relative path; this checks it anyway.
    private string PathOf(EvidenceFile file)
    {
        var root = Path.GetFullPath(options.Directory!);
        var path = Path.GetFullPath(Path.Combine(root, file.ObjectKey));
        return path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? path
            : throw new InvalidOperationException("A document key resolved outside the evidence directory.");
    }
}
