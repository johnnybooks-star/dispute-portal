using System.Text;

namespace DisputePortal.Disputes.Domain.Tests;

/// <summary>
/// A document's type is read from its own bytes, never from its name or the type the browser claims, and a PDF that
/// can run code or carry other files is refused.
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
    public void A_pdf_that_can_run_code_or_carry_other_files_is_refused(string body) =>
        EvidenceRules.HasActiveContent(Pdf(body)).ShouldBeTrue();

    [Theory]
    [InlineData("1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj")]
    [InlineData("1 0 obj << /OpenAction [3 0 R /Fit] >> endobj")] // Opening at the first page is not code
    [InlineData("BT /F1 12 Tf (Paid by card: JavaScript workshop) Tj ET")] // The word in text, not as a name
    [InlineData("1 0 obj << /JSON 5 >> endobj")] // A different name that starts the same way
    public void An_ordinary_pdf_is_accepted(string body) =>
        EvidenceRules.HasActiveContent(Pdf(body)).ShouldBeFalse();
}
