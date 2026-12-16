using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DisputePortal.Disputes.Application;
using DisputePortal.Disputes.Domain;
using DisputePortal.Disputes.Infrastructure.Tests;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DisputePortal.Disputes.Api.Tests;

/// <summary>
/// Adding and opening supporting documents through the API, against a real database: a client adds a document to
/// their own dispute and gets exactly it back as a download; anything that is not a PDF, JPEG or PNG, a PDF that can
/// run code, or a sixth document is turned away; nobody else can open or add to the dispute; and staff can open it.
/// </summary>
public sealed class EvidenceApiTests(PostgresDatabase database) : IAsyncDisposable
{
    // The shape of a PNG: its signature, the start of a header chunk and the IEND chunk every PNG ends with.
    private static readonly byte[] Png =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 1, 2, 3,
        0, 0, 0, 0, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82,
    ];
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
    public async Task A_picture_with_another_file_after_it_is_turned_away()
    {
        var (client, dispute) = await OwnDisputeAsync();
        byte[] polyglot = [.. Png, .. Statement];

        var response = await AddAsync(client, dispute, polyglot, "slip.png", await CurrentAsync(client, dispute), "image/png");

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
    public async Task Someone_else_s_dispute_or_a_full_one_is_refused_before_the_file_is_read()
    {
        // Junk that would be a 415 if it were read: answered 404 and 422 instead, which shows the cheap checks run
        // first, so nobody can make the service hold 5 MB for a dispute they can't add to.
        byte[] junk = [1, 2, 3, 4];
        var (owner, dispute) = await OwnDisputeAsync();
        var (stranger, _) = await OwnDisputeAsync();

        var foreign = await AddAsync(stranger, dispute, junk, "x.pdf", await CurrentAsync(owner, dispute));
        foreign.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        for (var i = 0; i < EvidenceRules.MaxFilesPerDispute; i++)
        {
            (await AddAsync(owner, dispute, Png, $"slip {i}.png", await CurrentAsync(owner, dispute))).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var full = await AddAsync(owner, dispute, junk, "x.pdf", await CurrentAsync(owner, dispute));
        full.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await full.Content.ReadAsStringAsync(Token)).ShouldContain("TooManyDocuments");
    }

    [Fact]
    public async Task Only_so_many_uploads_run_at_once_and_the_rest_are_asked_to_try_again()
    {
        // Each upload holds its file in memory while it is scanned and stored, so an instance takes only so many at a
        // time (Evidence:ConcurrentUploads). Here one: the first is held at the scanner while the second arrives.
        var scanner = new HeldScanner();
        await using var limited = _api.WithWebHostBuilder(builder => builder
            .UseSetting("Evidence:ConcurrentUploads", "1")
            .ConfigureTestServices(services => services.AddSingleton<IMalwareScanner>(scanner)));
        var (_, first) = await OwnDisputeAsync();
        var owner = await OwnerAsync(first);
        var (_, second) = await OwnDisputeAsync(owner);
        var client = CustomerApiFactory.AsClient(limited.CreateClient(), owner);

        var held = AddAsync(client, first, Png, "first.png", await CurrentAsync(client, first));
        await scanner.Started.WaitAsync(TimeSpan.FromSeconds(10), Token);
        var refused = await AddAsync(client, second, Png, "second.png", await CurrentAsync(client, second));
        scanner.Release();

        refused.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        refused.Headers.RetryAfter!.Delta.ShouldNotBeNull();
        (await held).StatusCode.ShouldBe(HttpStatusCode.OK);
        await NothingKeptAsync(second);
    }

    [Fact]
    public async Task Uploads_racing_on_the_same_version_store_one_document_and_leave_nothing_else_behind()
    {
        // Documents are kept write-once, so a file stored for an upload that then loses the race could never be
        // deleted. Only the upload that holds the dispute may store anything; the others are told it has changed.
        var (client, dispute) = await OwnDisputeAsync();
        var version = await CurrentAsync(client, dispute);

        var responses = await Task.WhenAll(Enumerable.Range(0, 4)
            .Select(i => AddAsync(client, dispute, Png, $"slip {i}.png", version)));

        responses.Count(r => r.StatusCode == HttpStatusCode.OK).ShouldBe(1);
        responses.Where(r => r.StatusCode != HttpStatusCode.OK).ShouldAllBe(r => r.StatusCode == HttpStatusCode.PreconditionFailed);
        await using var context = database.CreateContext();
        (await context.Set<EvidenceFile>().CountAsync(e => e.DisputeId == dispute, Token)).ShouldBe(1);
        StoredFiles(dispute).Length.ShouldBe(1);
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
    public async Task Every_time_staff_open_a_client_s_document_it_is_recorded_who_opened_which()
    {
        // Any consultant may open a case and its documents, as the team covers each other's clients. What they open is
        // recorded as a security event: who, which dispute, which document, and never the file's name.
        var events = new SecurityEvents();
        await using var recorded = _api.WithWebHostBuilder(builder => builder.ConfigureLogging(logging => logging.AddProvider(events)));
        var (client, dispute) = await OwnDisputeAsync();
        var added = await (await AddAsync(client, dispute, Statement, "bank statement.pdf", await CurrentAsync(client, dispute))).Content.ReadFromJsonAsync<JsonElement>(Token);
        var documentId = added.GetProperty("documents")[0].GetProperty("id").GetString()!;
        var staffId = Guid.CreateVersion7();
        var staff = recorded.CreateClient();
        foreach (var header in _api.StaffFor(staffId, "Agent").DefaultRequestHeaders)
        {
            staff.DefaultRequestHeaders.Add(header.Key, header.Value);
        }

        var download = await staff.GetAsync(new Uri($"/api/v1/staff/disputes/{dispute}/evidence/{documentId}", UriKind.Relative), Token);

        download.StatusCode.ShouldBe(HttpStatusCode.OK);
        var opened = events.Messages.ShouldHaveSingleItem();
        opened.ShouldContain(staffId.ToString());
        opened.ShouldContain(dispute.ToString());
        opened.ShouldContain(documentId);
        opened.ShouldNotContain("bank statement");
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

    private async Task<Guid> OwnerAsync(Guid dispute)
    {
        await using var context = database.CreateContext();
        return await context.Disputes.Where(d => d.Id == dispute).Select(d => d.CustomerId).SingleAsync(Token);
    }

    /// <summary>The API's security events, as they would reach the log store.</summary>
    private sealed class SecurityEvents : ILoggerProvider
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _messages = new();

        public IReadOnlyCollection<string> Messages => _messages;

        public ILogger CreateLogger(string categoryName) => categoryName == "DisputePortal.Security"
            ? new Recorder(_messages)
            : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

        public void Dispose()
        {
        }

        private sealed class Recorder(System.Collections.Concurrent.ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                messages.Enqueue(formatter(state, exception));
        }
    }

    /// <summary>A scanner that holds the first scan until released, and passes every scan as clean.</summary>
    private sealed class HeldScanner : IMalwareScanner
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => _started.Task;

        public void Release() => _released.TrySetResult();

        private int _scans;

        public async Task<MalwareVerdict> ScanAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _scans) == 1)
            {
                _started.TrySetResult();
                await _released.Task.WaitAsync(cancellationToken);
            }

            return MalwareVerdict.Clean;
        }
    }

    /// <summary>Neither a record nor a stored file: a refused document leaves nothing behind in either place.</summary>
    private async Task NothingKeptAsync(Guid dispute)
    {
        await using var context = database.CreateContext();
        (await context.Set<EvidenceFile>().CountAsync(e => e.DisputeId == dispute, Token)).ShouldBe(0);
        StoredFiles(dispute).ShouldBeEmpty();
    }

    /// <summary>The files the store holds for a dispute, whether or not a record points to them.</summary>
    private string[] StoredFiles(Guid dispute)
    {
        var folder = Path.GetDirectoryName(Path.Combine(_api.EvidenceDirectory, EvidenceFile.KeyFor(dispute, Guid.Empty)))!;
        return Directory.Exists(folder) ? Directory.GetFiles(folder) : [];
    }
}
