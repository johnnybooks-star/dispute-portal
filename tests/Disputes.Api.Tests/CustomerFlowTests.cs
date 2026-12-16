using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DisputePortal.Disputes.Infrastructure.CoreBanking;
using DisputePortal.Disputes.Infrastructure.Tests;
using Microsoft.Extensions.DependencyInjection;
using static DisputePortal.Disputes.Api.Tests.CustomerApiFactory;

namespace DisputePortal.Disputes.Api.Tests;

/// <summary>
/// The client's journey through the API, against a real PostgreSQL: see transactions, lodge a dispute, follow it,
/// act on it, and see the history. Each test uses its own transaction, because a transaction can only have one open
/// dispute.
/// </summary>
public sealed class CustomerFlowTests(PostgresDatabase database) : IAsyncLifetime
{
    private readonly CustomerApiFactory _api = new(database);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await _api.Services.SeedDemoHistoryAsync(Token);

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    [Fact]
    public async Task Requests_without_a_signed_in_client_are_refused()
    {
        var response = await _api.CreateClient().GetAsync(new Uri("/api/v1/transactions", UriKind.Relative), Token);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
    }

    [Fact]
    public async Task The_client_sees_their_name_and_transactions_with_what_can_be_disputed_and_why_not()
    {
        var client = _api.ClientFor(DemoClient);

        (await GetJsonAsync(client, "/api/v1/me")).GetProperty("firstName").GetString().ShouldBe(SimulatedCoreBanking.DemoFirstName);

        var transactions = (await GetJsonAsync(client, "/api/v1/transactions")).EnumerateArray().ToList();
        JsonElement Find(string id) => transactions.Single(t => t.GetProperty("id").GetString() == id);

        // A pending purchase, money received, and a debit order past 60 days, each with the reason in plain words.
        BlockersOf(Find("TXN-D001-0101")).ShouldContain("TransactionPending");
        BlockersOf(Find("TXN-D001-0107")).ShouldContain("NotADisputableDebit");
        BlockersOf(Find("TXN-D001-0115")).ShouldContain("OutsideDisputeWindow");
        Find("TXN-D001-0115").GetProperty("blockers")[0].GetProperty("message").GetString()!.ShouldContain("Debit orders");

        // A scam payment by EFT offers the scam route, with the client's words for it.
        var eft = Find("TXN-D001-0106");
        eft.GetProperty("canDispute").GetBoolean().ShouldBeTrue();
        eft.GetProperty("reasons").EnumerateArray()
            .ShouldContain(r => r.GetProperty("label").GetString() == "I was tricked into paying someone");
        eft.GetProperty("disputeBy").GetString().ShouldNotBeNullOrEmpty();
    }

    [Fact]
    public async Task Another_client_never_sees_or_changes_someone_else_s_dispute()
    {
        var owner = _api.ClientFor(DemoClient);
        var created = await SubmitAsync(owner, "TXN-D001-0111", "IncorrectAmount", "I was charged R842.50 for a R482.50 shop.", 36_000);
        var id = created.Json.GetProperty("summary").GetProperty("id").GetString();

        // Only part of the payment is disputed, and the client can see both amounts.
        created.Json.GetProperty("summary").GetProperty("amountMinor").GetInt64().ShouldBe(36_000);
        created.Json.GetProperty("summary").GetProperty("transactionAmountMinor").GetInt64().ShouldBe(84_250);

        var stranger = _api.ClientFor(OtherClient);
        (await stranger.GetAsync(new Uri($"/api/v1/disputes/{id}", UriKind.Relative), Token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        using var withdraw = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/disputes/{id}/withdraw");
        withdraw.Headers.IfMatch.ParseAdd(created.ETag);
        (await stranger.SendAsync(withdraw, Token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        (await GetJsonAsync(stranger, "/api/v1/disputes")).GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task Lodging_a_dispute_gives_a_reference_a_committed_date_and_a_timeline_and_blocks_a_second_one()
    {
        var client = _api.ClientFor(DemoClient);

        var created = await SubmitAsync(client, "TXN-D001-0102", "DuplicateCharge", "I was charged twice for one order.");

        created.Status.ShouldBe(HttpStatusCode.Created);
        var summary = created.Json.GetProperty("summary");
        summary.GetProperty("reference").GetString().ShouldStartWith("DSP-");
        summary.GetProperty("statusLabel").GetString().ShouldBe("Received");
        summary.GetProperty("resolutionDueAt").GetDateTimeOffset().ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddDays(29));
        created.Json.GetProperty("whyThisDate").GetString()!.ShouldStartWith("We give you an answer within 30 days");
        var timeline = created.Json.GetProperty("timeline").EnumerateArray().ToList();
        timeline.Count.ShouldBe(2);
        var lodged = timeline[0];
        lodged.GetProperty("title").GetString().ShouldBe("We received your dispute");
        lodged.GetProperty("by").GetString().ShouldBe("You");
        lodged.GetProperty("resolutionDate").GetDateTimeOffset().ShouldBe(summary.GetProperty("resolutionDueAt").GetDateTimeOffset());

        // The system has already looked for the second payment, before anyone picks the dispute up.
        var checks = timeline[1];
        checks.GetProperty("title").GetString().ShouldBe("We checked your transactions");
        checks.GetProperty("by").GetString().ShouldBe("Automatic");
        var found = checks.GetProperty("details").EnumerateArray().ShouldHaveSingleItem();
        found.GetProperty("label").GetString().ShouldBe("What we found");
        found.GetProperty("text").GetString()!.ShouldStartWith("We found another payment for the same amount to Mzansi Online Store on ");

        // The transaction now points at the open dispute, and a second attempt is refused with its reference.
        var transaction = (await GetJsonAsync(client, "/api/v1/transactions")).EnumerateArray()
            .Single(t => t.GetProperty("id").GetString() == "TXN-D001-0102");
        transaction.GetProperty("openDispute").GetProperty("reference").GetString().ShouldBe(summary.GetProperty("reference").GetString());

        var again = await SubmitAsync(client, "TXN-D001-0102", "DuplicateCharge", "Trying again.");
        again.Status.ShouldBe(HttpStatusCode.Conflict);
        again.Json.GetProperty("existing").GetProperty("reference").GetString().ShouldBe(summary.GetProperty("reference").GetString());
    }

    [Fact]
    public async Task A_dispute_that_breaks_the_rules_is_refused_with_every_reason()
    {
        var client = _api.ClientFor(DemoClient);

        // "The ATM didn't give me my cash" for a pending card purchase: two rules broken at once.
        var refused = await SubmitAsync(client, "TXN-D001-0101", "CashNotDispensed", "No cash came out.");

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        refused.Json.GetProperty("violations").EnumerateArray().Select(v => v.GetProperty("code").GetString())
            .ShouldBe(["TransactionPending", "ReasonNotAllowed"], ignoreOrder: true);
    }

    [Fact]
    public async Task Changes_need_the_current_version_so_nothing_is_overwritten()
    {
        var client = _api.ClientFor(DemoClient);
        var created = await SubmitAsync(client, "TXN-D001-0103", "DuplicateCharge", "Charged twice for one order.");
        var id = created.Json.GetProperty("summary").GetProperty("id").GetString();

        // The dispute changes in another tab: the client marks it urgent there.
        using var elsewhere = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/disputes/{id}/hardship")
        {
            Content = JsonContent.Create(new { hardship = true }),
        };
        elsewhere.Headers.IfMatch.ParseAdd(created.ETag);
        var changed = await client.SendAsync(elsewhere, Token);
        var current = changed.Headers.ETag!.Tag;
        current.ShouldNotBe(created.ETag);

        // No version: refused. The version from before that change: refused. The current version: accepted.
        (await PostAsync(client, $"/api/v1/disputes/{id}/withdraw", ifMatch: null)).StatusCode.ShouldBe(HttpStatusCode.PreconditionRequired);
        (await PostAsync(client, $"/api/v1/disputes/{id}/withdraw", created.ETag)).StatusCode.ShouldBe(HttpStatusCode.PreconditionFailed);

        var withdrawn = await PostAsync(client, $"/api/v1/disputes/{id}/withdraw", current);
        withdrawn.StatusCode.ShouldBe(HttpStatusCode.OK);
        withdrawn.Headers.ETag!.Tag.ShouldNotBe(current);

        var body = await withdrawn.Content.ReadFromJsonAsync<JsonElement>(Token);
        body.GetProperty("summary").GetProperty("statusLabel").GetString().ShouldBe("Withdrawn");
        body.GetProperty("timeline").EnumerateArray().Last().GetProperty("nextSteps").GetString().ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task A_client_can_say_they_cannot_cover_essentials_and_take_it_back()
    {
        var client = _api.ClientFor(DemoClient);
        var created = await SubmitAsync(client, "TXN-D001-0104", "CancelledRecurringStillCharged", "I cancelled in October.", hardship: true);
        created.Json.GetProperty("summary").GetProperty("urgent").GetBoolean().ShouldBeTrue();
        created.Json.GetProperty("actions").GetProperty("canRemoveHardship").GetBoolean().ShouldBeTrue();

        var id = created.Json.GetProperty("summary").GetProperty("id").GetString();
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/disputes/{id}/hardship")
        {
            Content = JsonContent.Create(new { hardship = false }),
        };
        request.Headers.IfMatch.ParseAdd(created.ETag);
        var removed = await client.SendAsync(request, Token);

        removed.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await removed.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("summary").GetProperty("urgent").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task The_history_shows_ended_disputes_with_what_the_client_was_told_and_no_staff_identities()
    {
        var client = _api.ClientFor(DemoClient);

        var history = (await GetJsonAsync(client, "/api/v1/disputes?view=history")).EnumerateArray().ToList();
        var active = (await GetJsonAsync(client, "/api/v1/disputes?view=active")).EnumerateArray().ToList();

        history.Select(d => d.GetProperty("transactionId").GetString()).ShouldContain("TXN-D001-0113");
        history.Select(d => d.GetProperty("transactionId").GetString()).ShouldContain("TXN-D001-0114");
        active.Select(d => d.GetProperty("transactionId").GetString()).ShouldContain("TXN-D001-0110");
        history.ShouldAllBe(d => d.GetProperty("status").GetString() == "Withdrawn" || d.GetProperty("status").GetString() == "Closed");

        // The final decision: the reasons, what was considered, and the ombud's details, as the client was told.
        var finalId = history.Single(d => d.GetProperty("transactionId").GetString() == "TXN-D001-0114").GetProperty("id").GetString();
        var response = await client.GetAsync(new Uri($"/api/v1/disputes/{finalId}", UriKind.Relative), Token);
        var text = await response.Content.ReadAsStringAsync(Token);
        var final = JsonDocument.Parse(text).RootElement;

        var closing = final.GetProperty("timeline").EnumerateArray().Last();
        closing.GetProperty("nextSteps").GetString()!.ShouldContain("National Financial Ombud");
        final.GetProperty("timeline").EnumerateArray()
            .SelectMany(e => e.GetProperty("details").EnumerateArray())
            .Select(d => d.GetProperty("label").GetString())
            .ShouldContain("What we looked at");

        // Consultants appear as "Our team", never by their identifiers.
        text.ShouldNotContain("0193f1a2-5a1e-7000-8000-00000000a001");
        text.ShouldNotContain("0193f1a2-5a1e-7000-8000-00000000a002");
    }

    [Fact]
    public async Task A_transaction_that_was_refunded_or_finally_declined_cannot_be_disputed_again()
    {
        var client = _api.ClientFor(DemoClient);
        var transactions = (await GetJsonAsync(client, "/api/v1/transactions")).EnumerateArray().ToList();

        // The seeded history: TXN-D001-0113 was refunded and TXN-D001-0114 ended in a final decline.
        foreach (var id in new[] { "TXN-D001-0113", "TXN-D001-0114" })
        {
            var transaction = transactions.Single(t => t.GetProperty("id").GetString() == id);
            transaction.GetProperty("canDispute").GetBoolean().ShouldBeFalse();
            BlockersOf(transaction).ShouldContain("AlreadyDecided");
        }

        var again = await SubmitAsync(client, "TXN-D001-0114", "UnauthorisedOrFraud", "Please look again.");
        again.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        again.Json.GetProperty("violations")[0].GetProperty("message").GetString()!.ShouldContain("National Financial Ombud");

        // A withdrawn dispute leaves the transaction open to dispute again (TXN-D001-0112 was withdrawn).
        transactions.Single(t => t.GetProperty("id").GetString() == "TXN-D001-0112").GetProperty("canDispute").GetBoolean().ShouldBeTrue();
    }

    [Theory]
    [InlineData("*")]
    [InlineData("\"\"")]
    [InlineData("W/\"0\"")]
    public async Task A_version_that_is_not_a_specific_version_is_refused_as_missing(string ifMatch)
    {
        var client = _api.ClientFor(DemoClient);
        var created = await SubmitAsync(client, "TXN-D001-0118", "UnauthorisedOrFraud", "I never signed up for this.");
        var id = created.Json.GetProperty("summary").GetProperty("id").GetString();

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/disputes/{id}/withdraw");
        request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        (await client.SendAsync(request, Token)).StatusCode.ShouldBe(HttpStatusCode.PreconditionRequired);

        // Clean up, so the transaction is free for the next case of this theory.
        (await PostAsync(client, $"/api/v1/disputes/{id}/withdraw", created.ETag)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_reason_sent_as_a_number_is_a_bad_request_not_a_server_error()
    {
        var response = await _api.ClientFor(DemoClient).PostAsJsonAsync(
            new Uri("/api/v1/disputes", UriKind.Relative),
            new { transactionId = "TXN-D001-0108", reason = 99, description = "Test.", hardship = false },
            Token);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task An_unknown_view_is_a_bad_request() =>
        (await _api.ClientFor(DemoClient).GetAsync(new Uri("/api/v1/disputes?view=everything", UriKind.Relative), Token))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);

    [Fact]
    public async Task A_description_that_fits_another_reason_better_gets_a_kind_suggestion_and_never_a_refusal()
    {
        var client = _api.ClientFor(DemoClient);

        var suggested = await CheckReasonAsync(client, "TXN-D001-0104", "UnauthorisedOrFraud", "i cancelled this subscription");
        suggested.Status.ShouldBe(HttpStatusCode.OK);
        var suggestion = suggested.Json.GetProperty("suggestion");
        suggestion.GetProperty("code").GetString().ShouldBe("CancelledRecurringStillCharged");
        suggestion.GetProperty("label").GetString().ShouldBe("I cancelled, but I'm still being charged");
        suggestion.GetProperty("message").GetString()!.ShouldContain("If your choice is right, you can keep it.");

        var fits = await CheckReasonAsync(client, "TXN-D001-0104", "CancelledRecurringStillCharged", "i cancelled this subscription");
        fits.Json.GetProperty("suggestion").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task Checking_a_reason_for_a_transaction_that_is_not_the_client_s_is_a_404() =>
        (await CheckReasonAsync(_api.ClientFor(DemoClient), "TXN-SOMEONE-ELSE", "DuplicateCharge", "twice")).Status
            .ShouldBe(HttpStatusCode.NotFound);

    [Fact]
    public async Task An_oversized_body_is_refused_with_413_before_it_is_read()
    {
        var huge = System.Text.Encoding.UTF8.GetBytes(
            $"{{\"transactionId\":\"TXN-D001-0104\",\"reason\":\"DuplicateCharge\",\"description\":\"{new string('x', 100 * 1024)}\"}}");
        using var body = new ByteArrayContent(huge);
        body.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");

        var response = await _api.ClientFor(DemoClient).PostAsync(new Uri("/api/v1/disputes/reason-check", UriKind.Relative), body, Token);

        response.StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
    }

    [Fact]
    public async Task A_transaction_id_longer_than_any_real_one_is_treated_as_not_found() =>
        (await CheckReasonAsync(_api.ClientFor(DemoClient), new string('T', 200), "DuplicateCharge", "twice")).Status
            .ShouldBe(HttpStatusCode.NotFound);

    private static async Task<(HttpStatusCode Status, JsonElement Json)> CheckReasonAsync(
        HttpClient client, string transactionId, string reason, string description)
    {
        var response = await client.PostAsJsonAsync(
            new Uri("/api/v1/disputes/reason-check", UriKind.Relative), new { transactionId, reason, description }, Token);
        return (response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>(Token));
    }

    private static async Task<JsonElement> GetJsonAsync(HttpClient client, string path)
    {
        var response = await client.GetAsync(new Uri(path, UriKind.Relative), Token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await response.Content.ReadFromJsonAsync<JsonElement>(Token);
    }

    private static List<string?> BlockersOf(JsonElement transaction) =>
        [.. transaction.GetProperty("blockers").EnumerateArray().Select(b => b.GetProperty("code").GetString())];

    private static async Task<(HttpStatusCode Status, JsonElement Json, string ETag)> SubmitAsync(
        HttpClient client, string transactionId, string reason, string description, long? amountMinor = null, bool hardship = false)
    {
        var response = await client.PostAsJsonAsync(
            new Uri("/api/v1/disputes", UriKind.Relative),
            new { transactionId, reason, description, amountMinor, hardship },
            Token);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(Token);
        return (response.StatusCode, json, response.Headers.ETag?.Tag ?? string.Empty);
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string path, string? ifMatch)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        if (ifMatch is not null)
        {
            request.Headers.IfMatch.ParseAdd(ifMatch);
        }

        return client.SendAsync(request, Token);
    }
}
