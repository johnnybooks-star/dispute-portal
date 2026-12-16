using System.Security.Cryptography;
using DisputePortal.Disputes.Domain;

namespace DisputePortal.Disputes.Application;

/// <summary>
/// Supporting documents: a client adds one to their own dispute; the client and staff open them. A document is
/// checked before anything about it is kept, in this order, cheapest first: its size, its real type from its own
/// bytes, anything in a PDF that can run code, the dispute's own rules, then the malware scan. Only then is it stored
/// write-once and recorded on the dispute, whose timeline, audit trail and event follow as for any change. Storing and
/// recording happen while the dispute is held, so two uploads can never both store a file.
/// </summary>
public sealed class DisputeEvidence(
    IDisputeStore store,
    IEvidenceStore files,
    IMalwareScanner scanner,
    TimeProvider clock)
{
    /// <summary>
    /// The checks that need no file: the dispute is the client's, still at the version they saw, and can take another
    /// document. Run before the body is read, so nobody can make the service hold a file for a dispute they can't add
    /// to. <see cref="AddAsync"/> checks all of it again.
    /// </summary>
    public async Task CheckCanAddAsync(Guid customerId, Guid disputeId, int expectedVersion, CancellationToken cancellationToken)
    {
        var dispute = await store.FindAsync(customerId, disputeId, cancellationToken) ?? throw new NotFoundException();
        if (dispute.Version != expectedVersion)
        {
            throw new DisputeChangedException();
        }

        dispute.EnsureCanAddEvidence();
    }

    /// <summary>
    /// Adds a document to the client's dispute, made against the version they were looking at. Returns the dispute as
    /// saved.
    /// </summary>
    public async Task<Dispute> AddAsync(
        Guid customerId,
        Guid disputeId,
        int expectedVersion,
        string? fileName,
        Stream content,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);

        var bytes = await ReadAtMostAsync(content, EvidenceRules.MaxSizeBytes, cancellationToken);
        var contentType = EvidenceRules.ContentTypeOf(bytes)
            ?? throw new DocumentNotAcceptedException(DocumentProblem.UnsupportedType,
                "Please add a PDF, or a photo or screenshot as a JPEG or PNG.");

        if (!EvidenceRules.EndsAsItShould(bytes, contentType))
        {
            throw new DocumentNotAcceptedException(DocumentProblem.UnsupportedType,
                "This picture looks damaged or has something added to it. Please take a new photo or screenshot.");
        }

        if (contentType == EvidenceRules.Pdf && EvidenceRules.InspectPdf(bytes) is { } concern)
        {
            throw new DocumentNotAcceptedException(DocumentProblem.Unsafe, concern switch
            {
                PdfConcern.Encrypted => "This PDF is protected with a password, so we can't check it. Please save a copy "
                    + "without the password (Print, then Save as PDF), or add a photo of the page instead.",
                PdfConcern.CannotInspect => "We couldn't check this PDF. Please save it as a new PDF (Print, then Save as "
                    + "PDF), or add a photo of the page instead.",
                _ => "This PDF contains scripts, attached files or actions that open other files, which we can't accept. "
                    + "Please save it as a new PDF (Print, then Save as PDF), or add a photo of the page instead.",
            });
        }

        var dispute = await store.FindAsync(customerId, disputeId, cancellationToken) ?? throw new NotFoundException();
        if (dispute.Version != expectedVersion)
        {
            throw new DisputeChangedException();
        }

        var verdict = await scanner.ScanAsync(bytes, cancellationToken);
        if (verdict.IsInfected)
        {
            throw new DocumentNotAcceptedException(DocumentProblem.Unsafe,
                "Our security check couldn't accept this file. Please add a different copy, such as a photo of the "
                + "document.");
        }

        // A stored document can never be deleted, so only an upload that holds the dispute, still at the version the
        // client saw, may store one. Uploads racing on the same version wait here, and every one but the first is
        // told the dispute has changed before it stores anything.
        await using var hold = await store.HoldAsync(disputeId, expectedVersion, cancellationToken);
        var upload = new EvidenceUpload(fileName, contentType, bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes)), verdict.Scan!.Value);
        var file = dispute.AddEvidence(upload, clock.GetUtcNow());

        // Stored before it is recorded. If saving the record then fails, the file stays behind unreferenced, locked like
        // every other; the opposite order could record a document that was never kept.
        await files.PutAsync(file, bytes, cancellationToken);
        await store.SaveAsync(cancellationToken);
        await hold.CommitAsync(cancellationToken);
        return dispute;
    }

    /// <summary>One of the client's own documents, with its bytes, checked against the fingerprint taken when it was added.</summary>
    public async Task<(EvidenceFile File, byte[] Content)> OpenForClientAsync(
        Guid customerId, Guid disputeId, Guid evidenceId, CancellationToken cancellationToken)
    {
        var dispute = await store.FindAsync(customerId, disputeId, cancellationToken) ?? throw new NotFoundException();
        return await OpenAsync(dispute, evidenceId, cancellationToken);
    }

    /// <summary>A document on any dispute, for staff working the case.</summary>
    public async Task<(EvidenceFile File, byte[] Content)> OpenForStaffAsync(
        Guid disputeId, Guid evidenceId, CancellationToken cancellationToken)
    {
        var dispute = await store.FindForStaffAsync(disputeId, cancellationToken) ?? throw new NotFoundException();
        return await OpenAsync(dispute, evidenceId, cancellationToken);
    }

    private async Task<(EvidenceFile File, byte[] Content)> OpenAsync(Dispute dispute, Guid evidenceId, CancellationToken cancellationToken)
    {
        var file = dispute.Evidence.SingleOrDefault(e => e.Id == evidenceId) ?? throw new NotFoundException();
        var content = await files.GetAsync(file, cancellationToken);

        // Write-once storage should make this impossible. If it ever happens, the document is not served: what the
        // client or a consultant opens is always exactly what was added.
        if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(content)), file.Sha256, StringComparison.Ordinal))
        {
            throw new EvidenceIntegrityException($"Document {file.Id} on dispute {dispute.Id} does not match its recorded SHA-256.");
        }

        return (file, content);
    }

    /// <summary>
    /// Reads the whole document into memory, refusing it as soon as it passes the limit, so a client can never make
    /// the service hold more than one document's worth of bytes. The web server's own body limit stops it earlier.
    /// A form's file knows its length, so it is read once into an array of exactly that size; anything else is read
    /// in chunks.
    /// </summary>
    private static async Task<byte[]> ReadAtMostAsync(Stream content, long limit, CancellationToken cancellationToken)
    {
        if (content.CanSeek)
        {
            var length = content.Length - content.Position;
            if (length > limit)
            {
                throw new DocumentNotAcceptedException(DocumentProblem.TooLarge,
                    "That file is bigger than 5 MB. Please choose a smaller one, or take a photo of the page.");
            }

            if (length == 0)
            {
                throw new DocumentNotAcceptedException(DocumentProblem.UnsupportedType, "That file is empty. Please choose another.");
            }

            var exact = new byte[length];
            await content.ReadExactlyAsync(exact, cancellationToken);
            return exact;
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[81_920];
        int read;
        while ((read = await content.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > limit)
            {
                throw new DocumentNotAcceptedException(DocumentProblem.TooLarge,
                    "That file is bigger than 5 MB. Please choose a smaller one, or take a photo of the page.");
            }

            buffer.Write(chunk, 0, read);
        }

        if (buffer.Length == 0)
        {
            throw new DocumentNotAcceptedException(DocumentProblem.UnsupportedType, "That file is empty. Please choose another.");
        }

        return buffer.ToArray();
    }
}
