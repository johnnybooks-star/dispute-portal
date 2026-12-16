using System.IO.Compression;
using System.Text;

namespace DisputePortal.Disputes.Domain.Tests;

/// <summary>
/// A document's type is read from its own bytes, never from its name or the type the browser claims, and a PDF that
/// can run code, reach out or carry other files is refused, including when that is hidden in a compressed object
/// stream, as is ordinary from PDF 1.5. A PDF that can't be inspected is refused rather than trusted.
/// </summary>
public sealed class EvidenceInspectionTests
{
    private static readonly byte[] PngHeader = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] JpegHeader = [0xFF, 0xD8, 0xFF, 0xE0];

    private static byte[] Pdf(string body) => Encoding.ASCII.GetBytes($"%PDF-1.7\n{body}\n%%EOF\n");

    [Fact]
    public void Pdf_jpeg_and_png_are_recognised_by_their_first_bytes()
    {
        EvidenceRules.ContentTypeOf(Pdf("1 0 obj << /Type /Catalog >> endobj")).ShouldBe(EvidenceRules.Pdf);
        EvidenceRules.ContentTypeOf([.. PngHeader, 0, 0, 0, 13]).ShouldBe(EvidenceRules.Png);
        EvidenceRules.ContentTypeOf([.. JpegHeader, 0, 16]).ShouldBe(EvidenceRules.Jpeg);
    }

    // The last chunk of every PNG (length 0, IEND, its CRC), and the marker that ends every JPEG.
    private static readonly byte[] PngEnd = [0, 0, 0, 0, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82];
    private static readonly byte[] JpegEnd = [0xFF, 0xD9];

    [Fact]
    public void A_picture_that_ends_where_a_picture_ends_is_accepted()
    {
        EvidenceRules.EndsAsItShould([.. PngHeader, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, .. PngEnd], EvidenceRules.Png).ShouldBeTrue();
        EvidenceRules.EndsAsItShould([.. JpegHeader, 0, 16, 1, 2, .. JpegEnd], EvidenceRules.Jpeg).ShouldBeTrue();
        EvidenceRules.EndsAsItShould(Pdf("anything"), EvidenceRules.Pdf).ShouldBeTrue();
    }

    [Fact]
    public void A_picture_with_something_after_it_or_cut_short_is_refused()
    {
        // A picture's first bytes followed by a whole other file is the usual way to pass one off as the other.
        var hidden = Pdf("1 0 obj << /S /JavaScript /JS (x) >> endobj");
        EvidenceRules.EndsAsItShould([.. PngHeader, .. PngEnd, .. hidden], EvidenceRules.Png).ShouldBeFalse();
        EvidenceRules.EndsAsItShould([.. JpegHeader, .. JpegEnd, .. hidden], EvidenceRules.Jpeg).ShouldBeFalse();
        EvidenceRules.EndsAsItShould([.. PngHeader, 0, 0, 0, 13], EvidenceRules.Png).ShouldBeFalse();
        EvidenceRules.EndsAsItShould([.. JpegHeader, 0, 16], EvidenceRules.Jpeg).ShouldBeFalse();
    }

    [Theory]
    [InlineData("4D5A90000300")] // A Windows program, whatever its name says
    [InlineData("3C68746D6C3E")] // <html>
    [InlineData("504B0304")] // A zip archive, which includes Office documents
    [InlineData("474946383961")] // GIF89a
    [InlineData("89504E47")] // The start of a PNG header, cut short
    [InlineData("")]
    public void Anything_else_is_not_recognised(string hex) =>
        EvidenceRules.ContentTypeOf(Convert.FromHexString(hex)).ShouldBeNull();

    [Theory]
    [InlineData("1 0 obj << /OpenAction 2 0 R >> endobj 2 0 obj << /S /JavaScript /JS (app.alert(1)) >> endobj")]
    [InlineData("1 0 obj << /S /Launch /F (cmd.exe) >> endobj")]
    [InlineData("1 0 obj << /Names << /EmbeddedFiles 2 0 R >> >> endobj")]
    [InlineData("1 0 obj << /Type /EmbeddedFile >> endobj")]
    [InlineData("1 0 obj << /RichMedia 2 0 R >> endobj")]
    [InlineData("1 0 obj << /AcroForm << /XFA 2 0 R >> >> endobj")]
    [InlineData("1 0 obj << /S /J#61vaScript /JS (x) >> endobj")] // A name spelt with a hex escape
    [InlineData("1 0 obj << /S /#4Aava#53cript >> endobj")]
    [InlineData("1 0 obj << /OpenAction << /S /GoToR /F (\\\\server\\share\\x.pdf) >> >> endobj")] // Opens a remote file
    [InlineData("1 0 obj << /S /GoToE /T << /R /C >> >> endobj")]
    [InlineData("1 0 obj << /S /SubmitForm /F (https://example.com) >> endobj")] // Sends data out
    [InlineData("1 0 obj << /S /ImportData /F (data.fdf) >> endobj")]
    [InlineData("1 0 obj << /Type /Page /AA << /O 2 0 R >> >> endobj")] // Actions run when a page opens or closes
    public void A_pdf_that_can_run_code_or_carry_other_files_is_refused(string body) =>
        EvidenceRules.InspectPdf(Pdf(body)).ShouldBe(PdfConcern.ActiveContent);

    [Theory]
    [InlineData("/Type /ObjStm")]
    [InlineData("/Type /Obj#53tm")] // The stream's type spelt with a hex escape
    public void Code_hidden_in_a_compressed_object_stream_is_found(string type) =>
        EvidenceRules.InspectPdf(ObjectStream(type, "/FlateDecode", "2 0 << /S /JavaScript /JS (app.alert(1)) >>"))
            .ShouldBe(PdfConcern.ActiveContent);

    [Fact]
    public void An_ordinary_compressed_object_stream_is_accepted() =>
        EvidenceRules.InspectPdf(ObjectStream("/Type /ObjStm", "/FlateDecode", "2 0 << /Type /Page /Parent 1 0 R >>"))
            .ShouldBeNull();

    [Fact]
    public void An_object_stream_in_a_form_that_can_t_be_read_is_refused() =>
        EvidenceRules.InspectPdf(ObjectStream("/Type /ObjStm", "/LZWDecode", "2 0 << /Type /Page >>"))
            .ShouldBe(PdfConcern.CannotInspect);

    [Fact]
    public void An_object_stream_that_inflates_past_the_budget_is_refused()
    {
        // A few kilobytes that would become far more than any statement needs: refused, never inflated in full.
        var bomb = new string(' ', EvidenceRules.MaxInspectedBytes + 1);
        EvidenceRules.InspectPdf(ObjectStream("/Type /ObjStm", "/FlateDecode", bomb)).ShouldBe(PdfConcern.CannotInspect);
    }

    [Fact]
    public void A_password_protected_pdf_is_refused_because_it_can_t_be_checked() =>
        EvidenceRules.InspectPdf(Pdf("trailer << /Root 1 0 R /Encrypt 5 0 R >>")).ShouldBe(PdfConcern.Encrypted);

    [Theory]
    [InlineData("1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj")]
    [InlineData("1 0 obj << /OpenAction [3 0 R /Fit] >> endobj")] // Opening at the first page is not code
    [InlineData("BT /F1 12 Tf (Paid by card: JavaScript workshop) Tj ET")] // The word in text, not as a name
    [InlineData("1 0 obj << /JSON 5 >> endobj")] // A different name that starts the same way
    [InlineData("1 0 obj << /Type /Annot /Subtype /Link /A << /S /URI /URI (https://bank.example) >> >> endobj")] // A link
    public void An_ordinary_pdf_is_accepted(string body) =>
        EvidenceRules.InspectPdf(Pdf(body)).ShouldBeNull();

    /// <summary>A PDF whose objects are kept in one compressed object stream, as PDF writers do by default.</summary>
    private static byte[] ObjectStream(string type, string filter, string objects)
    {
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(Encoding.ASCII.GetBytes(objects));
        }

        var data = compressed.ToArray();
        using var pdf = new MemoryStream();
        pdf.Write(Encoding.ASCII.GetBytes(
            $"%PDF-1.7\n5 0 obj << {type} /N 1 /First 4 /Filter {filter} /Length {data.Length} >>\nstream\n"));
        pdf.Write(data);
        pdf.Write(Encoding.ASCII.GetBytes("\nendstream\nendobj\n%%EOF\n"));
        return pdf.ToArray();
    }
}
