using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DisputePortal.Disputes.Domain;
using DisputePortal.Disputes.Infrastructure.Tests;
using Microsoft.EntityFrameworkCore;

namespace DisputePortal.Disputes.Api.Tests;

/// <summary>
/// Adding and opening supporting documents through the API, against a real database: a client adds a document to
/// their own dispute and gets exactly it back as a download; anything that is not a PDF, JPEG or PNG, a PDF that can
/// run code, or a sixth document is turned away; nobody else can open or add to the dispute; and staff can open it.
/// </summary>
public sealed class EvidenceApiTests(PostgresDatabase database) : IAsyncDisposable
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 1, 2, 3];
    private static readonly byte[] Statement = Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj << /Type /Catalog >> endobj\n%%EOF\n");

    private readonly CustomerApiFactory _api = new(database);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_client_adds_a_document_and_downloads_exactly_what_they_added()
    {
        var (client, dispute) = await OwnDisputeAsync();

        var before = await CurrentAsync(client, dispute);
        var added = await AddAsync(client, dispute, Png, "till slip.png", before);

        added.StatusCode.ShouldBe(HttpStatusCode.OK, await added.Content.ReadAsStringAsync(Token));
        added.Headers.ETag!.Tag.ShouldNotBe(before);
        var json = await added.Content.ReadFromJsonAsync<JsonElement>(Token);
        var document = json.GetProperty("documents").EnumerateArray().ShouldHaveSingleItem();
        document.GetProperty("fileName").GetString().ShouldBe("till slip.png");
        document.GetProperty("contentType").GetString().ShouldBe("image/png");
        document.GetProperty("sizeBytes").GetInt64().ShouldBe(Png.Length);
        json.GetProperty("actions").GetProperty("documentsLeft").GetInt32().ShouldBe(4);
        json.GetProperty("timeline").EnumerateArray().Last().GetProperty("title").GetString().ShouldBe("You added a document");

        var download = await client.GetAsync(new Uri($"/api/v1/disputes/{dispute}/evidence/{document.GetProperty("id").GetString()}", UriKind.Relative), Token);
        download.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await download.Content.ReadAsByteArrayAsync(Token)).ShouldBe(Png);
        download.Content.Headers.ContentType!.MediaType.ShouldBe("image/png");
        download.Content.Headers.ContentDisposition!.DispositionType.ShouldBe("attachment");
        download.Headers.CacheControl!.NoStore.ShouldBeTrue();
    }

    [Fact]
    public async Task The_type_comes_from_the_file_not_its_name_so_a_renamed_program_is_turned_away()
    {
        var (client, dispute) = await OwnDisputeAsync();
        byte[] program = [0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00];

        var response = await AddAsync(client, dispute, program, "receipt.pdf", await CurrentAsync(client, dispute), "application/pdf");

        response.StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);
        await NothingKeptAsync(dispute);
    }

    [Fact]
    public async Task A_pdf_that_can_run_code_is_turned_away()
    {
        var (client, dispute) = await OwnDisputeAsync();
        var scripted = Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj << /OpenAction << /S /JavaScript /JS (app.alert(1)) >> >> endobj\n%%EOF\n");

        var response = await AddAsync(client, dispute, scripted, "statement.pdf", await CurrentAsync(client, dispute));

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await response.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("detail").GetString()!.ShouldContain("scripts");
        await NothingKeptAsync(dispute);
    }

    [Fact]
    public async Task A_sixth_document_is_turned_away()
    {
        var (client, dispute) = await OwnDisputeAsync();
        for (var version = 1; version <= EvidenceRules.MaxFilesPerDispute; version++)
        {
            (await AddAsync(client, dispute, Statement, $"page {version}.pdf", await CurrentAsync(client, dispute))).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var sixth = await AddAsync(client, dispute, Statement, "page 6.pdf", await CurrentAsync(client, dispute));

        sixth.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var json = await (await client.GetAsync(new Uri($"/api/v1/disputes/{dispute}", UriKind.Relative), Token)).Content.ReadFromJsonAsync<JsonElement>(Token);
        json.GetProperty("actions").GetProperty("canAddDocument").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task A_document_needs_the_version_the_client_was_looking_at()
    {
        var (client, dispute) = await OwnDisputeAsync();

        (await AddAsync(client, dispute, Png, "a.png", ifMatch: null)).StatusCode.ShouldBe(HttpStatusCode.PreconditionRequired);
        (await AddAsync(client, dispute, Png, "a.png", "\"999\"")).StatusCode.ShouldBe(HttpStatusCode.PreconditionFailed);
        await NothingKeptAsync(dispute);
    }

    [Fact]
    public async Task Nobody_else_can_add_to_or_open_a_client_s_documents()
    {
        var (client, dispute) = await OwnDisputeAsync();
        var added = await (await AddAsync(client, dispute, Png, "slip.png", await CurrentAsync(client, dispute))).Content.ReadFromJsonAsync<JsonElement>(Token);
        var documentId = added.GetProperty("documents")[0].GetProperty("id").GetString();
        var stranger = _api.ClientFor(Guid.CreateVersion7());

        (await AddAsync(stranger, dispute, Png, "mine.png", await CurrentAsync(client, dispute))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await stranger.GetAsync(new Uri($"/api/v1/disputes/{dispute}/evidence/{documentId}", UriKind.Relative), Token))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Another of the client's own disputes does not reach this document either.
        var (_, other) = await OwnDisputeAsync(OwnerOf(client));
        (await client.GetAsync(new Uri($"/api/v1/disputes/{other}/evidence/{documentId}", UriKind.Relative), Token))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Staff_working_the_case_see_and_open_the_document_marked_as_not_scanned_here()
    {
        var (client, dispute) = await OwnDisputeAsync();
        var added = await (await AddAsync(client, dispute, Statement, "bank statement.pdf", await CurrentAsync(client, dispute))).Content.ReadFromJsonAsync<JsonElement>(Token);
        var documentId = added.GetProperty("documents")[0].GetProperty("id").GetString();
        var staff = _api.StaffFor(Guid.CreateVersion7(), "Agent");

        var case_ = await (await staff.GetAsync(new Uri($"/api/v1/staff/disputes/{dispute}", UriKind.Relative), Token)).Content.ReadFromJsonAsync<JsonElement>(Token);
        var document = case_.GetProperty("documents").EnumerateArray().ShouldHaveSingleItem();
        document.GetProperty("fileName").GetString().ShouldBe("bank statement.pdf");
        document.GetProperty("scanned").GetBoolean().ShouldBeFalse();

        var download = await staff.GetAsync(new Uri($"/api/v1/staff/disputes/{dispute}/evidence/{documentId}", UriKind.Relative), Token);
        (await download.Content.ReadAsByteArrayAsync(Token)).ShouldBe(Statement);
    }

    [Fact]
    public async Task A_stored_document_that_no_longer_matches_its_fingerprint_is_never_served()
    {
        var (client, dispute) = await OwnDisputeAsync();
        var added = await (await AddAsync(client, dispute, Png, "slip.png", await CurrentAsync(client, dispute))).Content.ReadFromJsonAsync<JsonElement>(Token);
        var documentId = Guid.Parse(added.GetProperty("documents")[0].GetProperty("id").GetString()!);

        // Someone with access to the store's disk changes the file.
        var path = Path.Combine(_api.EvidenceDirectory, EvidenceFile.KeyFor(dispute, documentId));
        File.SetAttributes(path, FileAttributes.Normal);
        await File.WriteAllBytesAsync(path, [.. Png, 0xFF], Token);

        (await client.GetAsync(new Uri($"/api/v1/disputes/{dispute}/evidence/{documentId}", UriKind.Relative), Token))
            .StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
    }

    [Fact]
    public async Task A_document_is_kept_read_only_and_its_record_can_never_be_changed()
    {
        var (client, dispute) = await OwnDisputeAsync();
        var added = await (await AddAsync(client, dispute, Png, "slip.png", await CurrentAsync(client, dispute))).Content.ReadFromJsonAsync<JsonElement>(Token);
        var documentId = Guid.Parse(added.GetProperty("documents")[0].GetProperty("id").GetString()!);

        File.GetAttributes(Path.Combine(_api.EvidenceDirectory, EvidenceFile.KeyFor(dispute, documentId)))
            .HasFlag(FileAttributes.ReadOnly).ShouldBeTrue();
        await using var context = database.CreateContext();
        await Should.ThrowAsync<Npgsql.PostgresException>(() =>
            context.Database.ExecuteSqlAsync($"UPDATE disputes.evidence SET file_name = 'changed.png' WHERE id = {documentId}", Token));
    }

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    /// <summary>The ETag of the dispute as the client sees it now, as the app sends it with each change.</summary>
    private static async Task<string> CurrentAsync(HttpClient client, Guid dispute) =>
        (await client.GetAsync(new Uri($"/api/v1/disputes/{dispute}", UriKind.Relative), Token)).Headers.ETag?.Tag ?? "\"0\"";

    private static Guid OwnerOf(HttpClient client) => Guid.Parse(client.DefaultRequestHeaders.GetValues("X-Customer-Id").Single());

    /// <summary>A dispute for a client of this test's own, so no other test can touch it.</summary>
    private async Task<(HttpClient Client, Guid Dispute)> OwnDisputeAsync(Guid? customerId = null)
    {
        var owner = customerId ?? Guid.CreateVersion7();
        var dispute = TestDisputes.New(customerId: owner);
        await using (var context = database.CreateContext())
        {
            context.Disputes.Add(dispute);
            await context.SaveChangesAsync(Token);
        }

        return (_api.ClientFor(owner), dispute.Id);
    }

    private static async Task<HttpResponseMessage> AddAsync(
        HttpClient client, Guid dispute, byte[] content, string fileName, string? ifMatch, string claimedType = "application/octet-stream")
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue(claimedType);
        form.Add(file, "file", fileName);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/disputes/{dispute}/evidence") { Content = form };
        if (ifMatch is not null)
        {
            request.Headers.IfMatch.ParseAdd(ifMatch);
        }

        return await client.SendAsync(request, Token);
    }

    private async Task NothingKeptAsync(Guid dispute)
    {
        await using var context = database.CreateContext();
        (await context.Set<EvidenceFile>().CountAsync(e => e.DisputeId == dispute, Token)).ShouldBe(0);
    }
}
