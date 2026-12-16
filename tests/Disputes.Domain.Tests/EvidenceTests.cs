using static DisputePortal.Disputes.Domain.Tests.TestData;

namespace DisputePortal.Disputes.Domain.Tests;

/// <summary>
/// The rules for a client's supporting documents: what may be added and when, how many, and that nothing the client
/// typed reaches a storage path or shows up disguised as something else.
/// </summary>
public sealed class EvidenceTests
{
    private static readonly DateTimeOffset Later = Now.AddHours(3);

    private static EvidenceUpload Pdf(string fileName = "receipt.pdf", long size = 48_000) =>
        new(fileName, EvidenceRules.Pdf, size, new string('a', 64), MalwareScan.Clean);

    [Fact]
    public void A_client_adds_a_document_and_the_timeline_records_it()
    {
        var dispute = SubmittedDispute();
        var version = dispute.Version;

        var file = dispute.AddEvidence(Pdf(), Later);

        dispute.Evidence.ShouldHaveSingleItem().ShouldBeSameAs(file);
        file.DisputeId.ShouldBe(dispute.Id);
        file.FileName.ShouldBe("receipt.pdf");
        file.ContentType.ShouldBe(EvidenceRules.Pdf);
        file.SizeBytes.ShouldBe(48_000);
        file.AddedAt.ShouldBe(Later);
        file.Scan.ShouldBe(MalwareScan.Clean);
        dispute.Version.ShouldBe(version + 1);

        var added = dispute.Events[^1];
        added.Type.ShouldBe(DisputeEventTypes.EvidenceAdded);
        added.ActorType.ShouldBe(ActorType.Client);
        added.Channel.ShouldBe(ContactChannel.Online);
        added.Data["evidenceId"].ShouldBe(file.Id.ToString());
        added.Data["fileName"].ShouldBe("receipt.pdf");
        added.Data["contentType"].ShouldBe(EvidenceRules.Pdf);
        added.Data["sizeBytes"].ShouldBe("48000");
    }

    [Fact]
    public void The_storage_key_comes_from_ids_never_from_what_the_client_named_the_file()
    {
        var dispute = SubmittedDispute();

        var file = dispute.AddEvidence(Pdf("../../bank/secrets.pdf"), Later);

        file.ObjectKey.ShouldBe($"evidence/{dispute.Id:N}/{file.Id:N}");
        file.ObjectKey.ShouldNotContain("secrets");
    }

    [Fact]
    public void The_file_name_is_part_of_what_the_audit_trail_keeps_as_a_fingerprint_only() =>
        DisputeEvent.FreeTextKeys.ShouldContain("fileName");

    [Fact]
    public void A_dispute_holds_at_most_five_documents()
    {
        var dispute = SubmittedDispute();
        for (var i = 0; i < EvidenceRules.MaxFilesPerDispute; i++)
        {
            dispute.AddEvidence(Pdf($"page-{i}.pdf"), Later);
        }

        var refused = Should.Throw<DisputeRuleViolationException>(() => dispute.AddEvidence(Pdf("one-more.pdf"), Later));

        refused.Violations.ShouldHaveSingleItem().Code.ShouldBe("TooManyDocuments");
        dispute.Evidence.Count.ShouldBe(EvidenceRules.MaxFilesPerDispute);
    }

    [Theory]
    [InlineData(DisputeStatus.Withdrawn)]
    [InlineData(DisputeStatus.Closed)]
    public void Nothing_can_be_added_once_the_dispute_has_ended(DisputeStatus status)
    {
        var dispute = InStatus(status);

        Should.Throw<InvalidDisputeTransitionException>(() => dispute.AddEvidence(Pdf(), Later));
        dispute.Evidence.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(DisputeStatus.InReview)]
    [InlineData(DisputeStatus.AwaitingClientInfo)]
    [InlineData(DisputeStatus.Declined)]
    public void A_document_can_be_added_while_the_dispute_is_open_including_to_support_an_appeal(DisputeStatus status)
    {
        var dispute = InStatus(status);

        dispute.AddEvidence(Pdf(), Later);

        dispute.Evidence.ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData("text/html", 1_000, "UnsupportedDocument")]
    [InlineData("application/x-msdownload", 1_000, "UnsupportedDocument")]
    [InlineData(EvidenceRules.Pdf, 0, "EmptyDocument")]
    [InlineData(EvidenceRules.Pdf, EvidenceRules.MaxSizeBytes + 1, "DocumentTooLarge")]
    public void Only_pdf_jpeg_and_png_up_to_five_megabytes_are_accepted(string contentType, long size, string code)
    {
        var dispute = SubmittedDispute();

        var refused = Should.Throw<DisputeRuleViolationException>(() =>
            dispute.AddEvidence(new EvidenceUpload("file", contentType, size, new string('a', 64), MalwareScan.Clean), Later));

        refused.Violations.ShouldHaveSingleItem().Code.ShouldBe(code);
    }

    [Fact]
    public void A_document_without_its_fingerprint_is_refused() =>
        Should.Throw<ArgumentException>(() => SubmittedDispute().AddEvidence(Pdf() with { Sha256 = "not-a-hash" }, Later));

    [Theory]
    [InlineData("receipt.pdf", EvidenceRules.Pdf, "receipt.pdf")]
    [InlineData("../../etc/passwd", EvidenceRules.Pdf, "passwd.pdf")]
    [InlineData(@"C:\Users\thandiwe\Downloads\invoice.exe", EvidenceRules.Pdf, "invoice.pdf")]
    [InlineData("photo.JPEG", EvidenceRules.Jpeg, "photo.jpg")]
    [InlineData("statement.png", EvidenceRules.Pdf, "statement.pdf")]
    [InlineData("<script>alert(1)</script>.png", EvidenceRules.Png, "script.png")]
    [InlineData("   ...   ", EvidenceRules.Jpeg, "document.jpg")]
    [InlineData(null, EvidenceRules.Png, "document.png")]
    [InlineData("line\nbreak\t.pdf", EvidenceRules.Pdf, "linebreak.pdf")]
    public void The_name_shown_is_cleaned_and_always_ends_in_what_the_file_really_is(string? clientName, string contentType, string shown) =>
        EvidenceRules.DisplayName(clientName, contentType).ShouldBe(shown);

    [Fact]
    public void Characters_that_reverse_or_hide_text_cannot_disguise_a_name()
    {
        // "receipt" + right-to-left override + "gpj.exe" displays as "receiptexe.jpg" in many viewers.
        var shown = EvidenceRules.DisplayName("receipt\u202Egpj.exe", EvidenceRules.Png);

        shown.ShouldBe("receiptgpj.png");
        shown.ShouldAllBe(c => char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format);
    }

    [Fact]
    public void A_long_name_is_shortened_and_keeps_its_true_extension()
    {
        var shown = EvidenceRules.DisplayName(new string('a', 400) + ".pdf", EvidenceRules.Pdf);

        shown.Length.ShouldBe(EvidenceRules.MaxFileNameLength);
        shown.ShouldEndWith(".pdf");
    }
}
