using System.Globalization;
using System.Text;

namespace DisputePortal.Disputes.Domain;

/// <summary>Whether a document was checked for malware before it was kept.</summary>
public enum MalwareScan
{
    /// <summary>Scanned and found clean. A document that is not clean is never kept.</summary>
    Clean,

    /// <summary>
    /// Kept without a scan, where no scanner is configured: allowed only in local environments (the demo and the
    /// default compose stack), and shown to staff as not checked.
    /// </summary>
    NotScanned,
}

/// <summary>What the client sends, once the application has inspected it: the type comes from the file's own bytes.</summary>
/// <param name="FileName">The name the client gave the file, before cleaning. Display only.</param>
/// <param name="ContentType">One of <see cref="EvidenceRules.AllowedContentTypes"/>, from the file's content.</param>
/// <param name="SizeBytes">The file's size.</param>
/// <param name="Sha256">The file's SHA-256, as 64 lower-case hex characters.</param>
/// <param name="Scan">Whether it was checked for malware.</param>
public sealed record EvidenceUpload(string? FileName, string ContentType, long SizeBytes, string Sha256, MalwareScan Scan);

/// <summary>
/// A supporting document the client added to their dispute: a receipt, a statement, a screenshot. The file itself is
/// kept in write-once storage under <see cref="ObjectKey"/>; this records what it is and proves it has not changed.
/// Nothing about it changes after it is added.
/// </summary>
public sealed class EvidenceFile
{
    // Used by the persistence layer when loading.
    private EvidenceFile()
    {
    }

    internal EvidenceFile(Guid id, Guid disputeId, EvidenceUpload upload, string fileName, DateTimeOffset addedAt)
    {
        Id = id;
        DisputeId = disputeId;
        ObjectKey = KeyFor(disputeId, id);
        FileName = fileName;
        ContentType = upload.ContentType;
        SizeBytes = upload.SizeBytes;
        Sha256 = upload.Sha256;
        Scan = upload.Scan;
        AddedAt = addedAt;
    }

    public Guid Id { get; private set; }

    public Guid DisputeId { get; private set; }

    /// <summary>Where the file is stored. Built from ids only, so nothing the client typed ever reaches a path.</summary>
    public string ObjectKey { get; private set; } = string.Empty;

    /// <summary>The name shown in the app and used for downloads, cleaned by <see cref="EvidenceRules.DisplayName"/>.</summary>
    public string FileName { get; private set; } = string.Empty;

    public string ContentType { get; private set; } = string.Empty;

    public long SizeBytes { get; private set; }

    /// <summary>The SHA-256 recorded when the file was added. A file is only served if it still matches.</summary>
    public string Sha256 { get; private set; } = string.Empty;

    public MalwareScan Scan { get; private set; }

    public DateTimeOffset AddedAt { get; private set; }

    /// <summary>The storage key for a document: <c>evidence/{dispute}/{document}</c>.</summary>
    public static string KeyFor(Guid disputeId, Guid evidenceId) =>
        string.Create(CultureInfo.InvariantCulture, $"evidence/{disputeId:N}/{evidenceId:N}");
}

/// <summary>The rules for supporting documents, in one place for the domain, the API and the web app.</summary>
public static class EvidenceRules
{
    public const string Pdf = "application/pdf";
    public const string Jpeg = "image/jpeg";
    public const string Png = "image/png";

    /// <summary>Enough for any receipt or statement, and a limit on what one request can make the bank keep forever.</summary>
    public const int MaxFilesPerDispute = 5;

    /// <summary>5 MB: a phone photo or a multi-page statement fits.</summary>
    public const long MaxSizeBytes = 5 * 1024 * 1024;

    public const int MaxFileNameLength = 100;

    /// <summary>The types accepted, with the extension each is shown with.</summary>
    public static IReadOnlyDictionary<string, string> AllowedContentTypes { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Pdf] = ".pdf",
        [Jpeg] = ".jpg",
        [Png] = ".png",
    };

    /// <summary>
    /// The document's type from its own first bytes: PDF, JPEG or PNG, or null for anything else. The file's name and
    /// the type the browser claims are never trusted: either can be anything the sender likes.
    /// </summary>
    public static string? ContentTypeOf(ReadOnlySpan<byte> content) =>
        content.StartsWith("%PDF-"u8) ? Pdf
        : content.StartsWith(PngSignature) ? Png
        : content.StartsWith(JpegSignature) ? Jpeg
        : null;

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] JpegSignature = [0xFF, 0xD8, 0xFF];

    /// <summary>
    /// Whether a PDF contains anything that can run code or carry other files: JavaScript, launch actions, embedded
    /// files, rich media or XFA forms. A receipt or statement needs none of them. PDF names may hide letters as
    /// <c>#xx</c> escapes (<c>/J#61vaScript</c>), so each name is decoded before it is compared.
    /// </summary>
    /// <remarks>
    /// Names inside compressed object streams are not visible here. This is a first filter, not the defence: the
    /// malware scan reads inside them, and documents are only ever downloaded, never opened in the app.
    /// </remarks>
    public static bool HasActiveContent(ReadOnlySpan<byte> pdf)
    {
        for (var i = 0; i < pdf.Length; i++)
        {
            if (pdf[i] != (byte)'/')
            {
                continue;
            }

            var name = new StringBuilder();
            var j = i + 1;
            for (; j < pdf.Length && !IsPdfDelimiter(pdf[j]); j++)
            {
                if (pdf[j] == (byte)'#' && j + 2 < pdf.Length
                    && byte.TryParse(pdf.Slice(j + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var escaped))
                {
                    name.Append((char)escaped);
                    j += 2;
                }
                else
                {
                    name.Append((char)pdf[j]);
                }
            }

            if (ActiveNames.Contains(name.ToString()))
            {
                return true;
            }

            i = j - 1;
        }

        return false;
    }

    private static readonly HashSet<string> ActiveNames = new(StringComparer.Ordinal)
    {
        "JavaScript", "JS", "Launch", "EmbeddedFile", "EmbeddedFiles", "RichMedia", "XFA",
    };

    // Whitespace and the characters that end a name in PDF syntax (ISO 32000, 7.2.2).
    private static bool IsPdfDelimiter(byte b) =>
        b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\f' or 0
            or (byte)'/' or (byte)'[' or (byte)']' or (byte)'<' or (byte)'>' or (byte)'(' or (byte)')'
            or (byte)'{' or (byte)'}' or (byte)'%';

    /// <summary>Why a document can't be added, or null if it can.</summary>
    public static RuleViolation? Problem(EvidenceUpload upload)
    {
        ArgumentNullException.ThrowIfNull(upload);
        return !AllowedContentTypes.ContainsKey(upload.ContentType)
            ? new("UnsupportedDocument", "Please add a PDF, JPEG or PNG file.")
            : upload.SizeBytes <= 0
                ? new("EmptyDocument", "That file is empty. Please choose another.")
                : upload.SizeBytes > MaxSizeBytes
                    ? new("DocumentTooLarge", "That file is bigger than 5 MB. Please choose a smaller one, or take a photo of the page.")
                    : null;
    }

    /// <summary>
    /// The name a document is shown with: the last part of whatever path the client's device sent, without characters
    /// that hide, reverse or break text or that file systems reject, at most <see cref="MaxFileNameLength"/>
    /// characters, and always with the extension of what the file really is, so a program can't pass as a receipt.
    /// </summary>
    public static string DisplayName(string? clientName, string contentType)
    {
        var extension = AllowedContentTypes.TryGetValue(contentType, out var known)
            ? known
            : throw new ArgumentException($"Unsupported content type '{contentType}'.", nameof(contentType));

        var name = clientName ?? string.Empty;
        name = name[(name.LastIndexOfAny(['/', '\\']) + 1)..];

        var kept = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            var category = char.GetUnicodeCategory(c);
            if (category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate
                or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned
                || c is '<' or '>' or ':' or '"' or '|' or '?' or '*')
            {
                continue;
            }

            kept.Append(c);
        }

        // The client's own extension, if any, is dropped: the true one is added below.
        var cleaned = kept.ToString();
        var dot = cleaned.LastIndexOf('.');
        var stem = (dot > 0 ? cleaned[..dot] : cleaned).Trim().Trim('.').Trim();
        if (stem.Length == 0)
        {
            stem = "document";
        }

        var room = MaxFileNameLength - extension.Length;
        return (stem.Length > room ? stem[..room].TrimEnd() : stem) + extension;
    }
}
