using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace DisputePortal.Disputes.Domain;

/// <summary>Why a PDF is not kept (<see cref="EvidenceRules.InspectPdf"/>).</summary>
public enum PdfConcern
{
    /// <summary>It can run code, open other files or addresses, or carry other files.</summary>
    ActiveContent,

    /// <summary>It is encrypted, so what it holds can't be checked.</summary>
    Encrypted,

    /// <summary>Part of it is stored in a form that can't be read within the inspection's limits.</summary>
    CannotInspect,
}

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
    /// Whether a picture ends where its format says it must: a PNG with its IEND chunk, a JPEG with its end-of-image
    /// marker. Anything after that, such as a whole other file appended to pass it off as a picture, means it is
    /// refused. This is a check of shape, not a full decode: data hidden inside a picture's own sections is left to the
    /// malware scan, and every document is only ever downloaded, never shown in the app. Other types pass.
    /// </summary>
    public static bool EndsAsItShould(ReadOnlySpan<byte> content, string contentType) => contentType switch
    {
        Png => content.EndsWith(PngEnd),
        Jpeg => content.Length > JpegSignature.Length + 1 && content.EndsWith(JpegEnd),
        _ => true,
    };

    private static readonly byte[] PngEnd = [0, 0, 0, 0, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82];
    private static readonly byte[] JpegEnd = [0xFF, 0xD9];

    /// <summary>
    /// The most an inspection inflates, across all of a PDF's object streams. Object streams hold the document's
    /// dictionaries, not its pictures, so a real statement needs a small fraction of this; anything past it is refused
    /// unread rather than inflated in full.
    /// </summary>
    public const int MaxInspectedBytes = 16 * 1024 * 1024;

    /// <summary>
    /// What makes a PDF unsafe to keep, or null if nothing does. A PDF is refused if it can run code, reach out to
    /// other files or addresses, or carry other files; if it is encrypted, because then it can't be checked; and if an
    /// object stream can't be read within <see cref="MaxInspectedBytes"/>. Names are read as PDF names (ISO 32000,
    /// 7.3.5), with #xx escapes decoded, both in the file as it is and inside compressed object streams, where PDF
    /// writers put most objects from PDF 1.5 on. Pictures and page contents are not inflated: no action can live there.
    /// The malware scan checks the file as well.
    /// </summary>
    public static PdfConcern? InspectPdf(ReadOnlySpan<byte> pdf)
    {
        var names = NamesIn(pdf);
        if (names.Contains("Encrypt"))
        {
            return PdfConcern.Encrypted;
        }

        if (names.Overlaps(ActiveNames))
        {
            return PdfConcern.ActiveContent;
        }

        var budget = (long)MaxInspectedBytes;
        foreach (var (dictionary, data) in Streams(pdf))
        {
            var keys = NamesIn(dictionary);
            if (!keys.Contains("ObjStm"))
            {
                continue;
            }

            // Only FlateDecode with no predictor is read; any other encoding of an object stream is refused, since what
            // it holds can't be checked.
            if (keys.Overlaps(OtherFilters) || keys.Contains("DecodeParms"))
            {
                return PdfConcern.CannotInspect;
            }

            var objects = keys.Contains("FlateDecode") ? Inflate(data, ref budget) : data.ToArray();
            if (objects is null)
            {
                return PdfConcern.CannotInspect;
            }

            if (NamesIn(objects).Overlaps(ActiveNames))
            {
                return PdfConcern.ActiveContent;
            }
        }

        return null;
    }

    // Actions that run code or open other files or addresses, and places that carry files or scripts. A link (/URI) is
    // not here: statements are full of them, and following one is the reader's choice, not something the file does.
    private static readonly HashSet<string> ActiveNames = new(StringComparer.Ordinal)
    {
        "JavaScript", "JS", "Launch", "EmbeddedFile", "EmbeddedFiles", "RichMedia", "XFA",
        "GoToR", "GoToE", "SubmitForm", "ImportData", "AA",
    };

    // Every standard filter but FlateDecode (ISO 32000, 7.4).
    private static readonly HashSet<string> OtherFilters = new(StringComparer.Ordinal)
    {
        "ASCIIHexDecode", "ASCII85Decode", "LZWDecode", "RunLengthDecode", "CCITTFaxDecode", "JBIG2Decode",
        "DCTDecode", "JPXDecode", "Crypt",
    };

    /// <summary>Every name in the bytes, with #xx escapes decoded.</summary>
    private static HashSet<string> NamesIn(ReadOnlySpan<byte> pdf)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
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

            names.Add(name.ToString());
            i = j - 1;
        }

        return names;
    }

    /// <summary>
    /// Each stream in the file with the dictionary before it: from the last <c>obj</c> keyword to <c>stream</c>, and
    /// the data from after its end of line up to <c>endstream</c>.
    /// </summary>
    private static List<(byte[] Dictionary, byte[] Data)> Streams(ReadOnlySpan<byte> pdf)
    {
        var streams = new List<(byte[], byte[])>();
        var from = 0;
        while (from < pdf.Length)
        {
            var at = pdf[from..].IndexOf("stream"u8);
            if (at < 0)
            {
                break;
            }

            at += from;
            var dataStart = at + "stream".Length;
            var isKeyword = (at < 3 || !pdf.Slice(at - 3, 3).SequenceEqual("end"u8))
                && dataStart < pdf.Length && (pdf[dataStart] == (byte)'\n' || pdf[dataStart] == (byte)'\r');
            if (!isKeyword)
            {
                from = dataStart;
                continue;
            }

            dataStart += pdf[dataStart] == (byte)'\r' && dataStart + 1 < pdf.Length && pdf[dataStart + 1] == (byte)'\n' ? 2 : 1;
            var dataEnd = pdf[dataStart..].IndexOf("endstream"u8);
            if (dataEnd < 0)
            {
                break;
            }

            var objectStart = pdf[..at].LastIndexOf("obj"u8);
            streams.Add((pdf[Math.Max(objectStart, 0)..at].ToArray(), pdf.Slice(dataStart, dataEnd).ToArray()));
            from = dataStart + dataEnd + "endstream".Length;
        }

        return streams;
    }

    /// <summary>The stream inflated, or null if it isn't valid zlib data or would pass what is left of the budget.</summary>
    private static byte[]? Inflate(byte[] data, ref long budget)
    {
        try
        {
            using var zlib = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress);
            using var output = new MemoryStream();
            var chunk = new byte[81_920];
            int read;
            while ((read = zlib.Read(chunk)) > 0)
            {
                budget -= read;
                if (budget < 0)
                {
                    return null;
                }

                output.Write(chunk, 0, read);
            }

            return output.ToArray();
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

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
