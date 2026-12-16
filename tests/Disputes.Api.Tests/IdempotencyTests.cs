using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DisputePortal.Disputes.Application;
using DisputePortal.Disputes.Domain;
using DisputePortal.Disputes.Infrastructure.Tests;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using static DisputePortal.Disputes.Api.Tests.CustomerApiFactory;

namespace DisputePortal.Disputes.Api.Tests;

/// <summary>
/// Lodging with an Idempotency-Key: a retry of the same request, for example after the network dropped the response,
/// gets the dispute the first attempt created instead of an error, and never creates a second one.
/// </summary>
/// <remarks>
/// Every test lodges on the same transaction, which no other API test uses, and withdraws afterwards so the next test
/// can lodge on it again. Tests in one class run one at a time.
/// </remarks>
public sealed class IdempotencyTests(PostgresDatabase database) : IAsyncLifetime
{
    private const string TransactionId = "TXN-D001-0105";
    private const string Header = "Idempotency-Key";

    private readonly CustomerApiFactory _api = new(database);
    private readonly List<(string Id, string ETag)> _lodged = [];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        var client = _api.ClientFor(DemoClient);
        foreach (var (id, _) in _lodged.DistinctBy(d => d.Id))
        {
            // Read the latest version: a test may have changed or withdrawn the dispute after lodging it.
            var current = await client.GetAsync(new Uri($"/api/v1/disputes/{id}", UriKind.Relative), Token);
            var json = await current.Content.ReadFromJsonAsync<JsonElement>(Token);
            if (!json.GetProperty("actions").GetProperty("canWithdraw").GetBoolean())
            {
                continue;
            }

            using var withdraw = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/disputes/{id}/withdraw");
            withdraw.Headers.IfMatch.Add(current.Headers.ETag!);
            (await client.SendAsync(withdraw, Token)).EnsureSuccessStatusCode();
        }

        await _api.DisposeAsync();
    }

    [Fact]
    public async Task A_retry_with_the_same_key_gets_the_dispute_the_first_attempt_created()
    {
        var client = _api.ClientFor(DemoClient);
        var key = NewKey();

        var first = await LodgeAsync(client, key, "The ATM gave me no cash.");
        var retry = await LodgeAsync(client, key, "The ATM gave me no cash.");

        first.Status.ShouldBe(HttpStatusCode.Created);
        first.Replayed.ShouldBeFalse();
        retry.Status.ShouldBe(HttpStatusCode.Created);
        retry.Replayed.ShouldBeTrue();
        retry.Id.ShouldBe(first.Id);
        retry.Reference.ShouldBe(first.Reference);
        retry.Location.ShouldBe(first.Location);
        retry.Json.GetProperty("timeline").GetArrayLength().ShouldBe(1, "the retry must not record a second lodging");
        (await OpenDisputesOnTheTransactionAsync(client)).ShouldBe(1);
    }

    [Fact]
    public async Task A_retry_after_the_dispute_changed_shows_it_as_it_is_now()
    {
        var client = _api.ClientFor(DemoClient);
        var key = NewKey();
        var first = await LodgeAsync(client, key, "The ATM gave me no cash.");

        using var hardship = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/disputes/{first.Id}/hardship")
        {
            Content = JsonContent.Create(new { hardship = true }),
        };
        hardship.Headers.IfMatch.ParseAdd(first.ETag);
        (await client.SendAsync(hardship, Token)).EnsureSuccessStatusCode();

        var retry = await LodgeAsync(client, key, "The ATM gave me no cash.");

        retry.Status.ShouldBe(HttpStatusCode.Created);
        retry.Id.ShouldBe(first.Id);
        retry.ETag.ShouldNotBe(first.ETag, "the retry returns the dispute's current version, so the app can act on it");
        retry.Json.GetProperty("summary").GetProperty("urgent").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task The_same_key_with_a_different_request_is_refused_and_changes_nothing()
    {
        var client = _api.ClientFor(DemoClient);
        var key = NewKey();
        var first = await LodgeAsync(client, key, "The ATM gave me no cash.");

        var different = await LodgeAsync(client, key, "Something else entirely.");

        different.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        different.Json.GetProperty("detail").GetString().ShouldNotBeNullOrEmpty();
        different.Replayed.ShouldBeFalse();
        var stored = await client.GetFromJsonAsync<JsonElement>(new Uri($"/api/v1/disputes/{first.Id}", UriKind.Relative), Token);
        stored.GetProperty("description").GetString().ShouldBe("The ATM gave me no cash.");
    }

    [Fact]
    public async Task A_retry_after_the_dispute_was_withdrawn_does_not_lodge_it_again()
    {
        var client = _api.ClientFor(DemoClient);
        var key = NewKey();
        var first = await LodgeAsync(client, key, "The ATM gave me no cash.");
        using var withdraw = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/disputes/{first.Id}/withdraw");
        withdraw.Headers.IfMatch.ParseAdd(first.ETag);
        (await client.SendAsync(withdraw, Token)).EnsureSuccessStatusCode();

        var retry = await LodgeAsync(client, key, "The ATM gave me no cash.");

        retry.Status.ShouldBe(HttpStatusCode.Created);
        retry.Replayed.ShouldBeTrue();
        retry.Id.ShouldBe(first.Id);
        retry.Json.GetProperty("summary").GetProperty("status").GetString().ShouldBe("Withdrawn");
        (await OpenDisputesOnTheTransactionAsync(client)).ShouldBe(0);
    }

    [Fact]
    public async Task Identical_requests_at_the_same_moment_create_one_dispute_and_all_get_it()
    {
        // Every request is held just before saving until all of them get there, so all of them have passed every
        // check and none has seen the others' dispute. Without the hold, they tend to run one after the other and the
        // race is never tested.
        const int requests = 4;
        var gate = new SaveGate(requests);
        await using var racing = _api.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            HoldSavesAt(services, gate)));
        var client = racing.CreateClient();
        client.DefaultRequestHeaders.Add("X-Customer-Id", DemoClient.ToString());
        var key = NewKey();

        var results = await Task.WhenAll(Enumerable.Range(0, requests).Select(_ => LodgeAsync(client, key, "The ATM gave me no cash.")));

        gate.Arrived.ShouldBe(requests, "every request must have reached the save at the same time");

        results.ShouldAllBe(r => r.Status == HttpStatusCode.Created);
        results.Select(r => r.Id).Distinct().ShouldHaveSingleItem();
        results.Count(r => !r.Replayed).ShouldBe(1, "exactly one request created the dispute");
        (await OpenDisputesOnTheTransactionAsync(client)).ShouldBe(1);
    }

    [Fact]
    public async Task Without_a_key_a_second_attempt_is_still_refused_with_the_open_dispute()
    {
        var client = _api.ClientFor(DemoClient);
        var first = await LodgeAsync(client, key: null, "The ATM gave me no cash.");

        var again = await LodgeAsync(client, key: null, "The ATM gave me no cash.");

        again.Status.ShouldBe(HttpStatusCode.Conflict);
        again.Json.GetProperty("existing").GetProperty("reference").GetString().ShouldBe(first.Reference);
    }

    [Theory]
    [InlineData("-")]
    [InlineData("short")]
    [InlineData("has spaces in the key value")]
    [InlineData("a-key-that-is-far-too-long-to-be-anything-but-a-mistake-or-an-attack-0123456789")]
    [InlineData("0193f1a2-5a1e-7000-8000-0000000000d1, 0193f1a2-5a1e-7000-8000-0000000000d2")]
    public async Task A_malformed_key_is_a_bad_request(string key)
    {
        var response = await LodgeAsync(_api.ClientFor(DemoClient), key, "The ATM gave me no cash.");

        response.Status.ShouldBe(HttpStatusCode.BadRequest);
        (await OpenDisputesOnTheTransactionAsync(_api.ClientFor(DemoClient))).ShouldBe(0);
    }

    [Fact]
    public async Task A_retry_gets_exactly_what_the_first_attempt_returned_and_what_a_later_read_returns()
    {
        // A client may compare or cache what it was given. The first answer is built from the new dispute in memory and
        // a retry or a read from what was saved, so every time must be written the same way: in UTC, to the
        // microsecond the database keeps. (The load test found the first answer at +02:00 with a tenth of a
        // microsecond more than the retry.)
        var client = _api.ClientFor(DemoClient);
        var key = NewKey();

        var first = await LodgeAsync(client, key, "The ATM gave me no cash.");
        var retry = await LodgeAsync(client, key, "The ATM gave me no cash.");
        var read = await client.GetFromJsonAsync<JsonElement>(new Uri($"/api/v1/disputes/{first.Id}", UriKind.Relative), Token);

        retry.Json.GetRawText().ShouldBe(first.Json.GetRawText());
        read.GetProperty("summary").GetRawText().ShouldBe(first.Json.GetProperty("summary").GetRawText());
        first.Json.GetProperty("summary").GetProperty("createdAt").GetString().ShouldEndWith("+00:00");
    }

    private static string NewKey() => Guid.NewGuid().ToString();

    /// <summary>Wraps the registered dispute store so every save waits at <paramref name="gate"/> first.</summary>
    private static void HoldSavesAt(IServiceCollection services, SaveGate gate)
    {
        var registered = services.Single(d => d.ServiceType == typeof(IDisputeStore));
        services.Remove(registered);
        services.AddScoped<IDisputeStore>(provider => new GatedStore(
            (IDisputeStore)ActivatorUtilities.CreateInstance(provider, registered.ImplementationType!), gate));
    }

    /// <summary>Releases everyone once the expected number of saves have arrived, or fails after ten seconds.</summary>
    private sealed class SaveGate(int expected)
    {
        private readonly TaskCompletionSource _everyone = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrived;

        public int Arrived => Volatile.Read(ref _arrived);

        public Task ArriveAsync(CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _arrived) == expected)
            {
                _everyone.TrySetResult();
            }

            return _everyone.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        }
    }

    private sealed class GatedStore(IDisputeStore inner, SaveGate gate) : IDisputeStore
    {
        public Task<Dispute?> FindAsync(Guid customerId, Guid disputeId, CancellationToken cancellationToken) =>
            inner.FindAsync(customerId, disputeId, cancellationToken);

        public Task<Dispute?> FindBySubmissionKeyAsync(Guid customerId, string key, CancellationToken cancellationToken) =>
            inner.FindBySubmissionKeyAsync(customerId, key, cancellationToken);

        public Task<IReadOnlyList<Dispute>> ListAsync(Guid customerId, CancellationToken cancellationToken) =>
            inner.ListAsync(customerId, cancellationToken);

        public Task<IReadOnlyList<OpenDispute>> ListOpenAsync(Guid customerId, CancellationToken cancellationToken) =>
            inner.ListOpenAsync(customerId, cancellationToken);

        public Task<string> NextReferenceAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
            inner.NextReferenceAsync(now, cancellationToken);

        public void Add(Dispute dispute) => inner.Add(dispute);

        public Task<Dispute?> FindForStaffAsync(Guid disputeId, CancellationToken cancellationToken) =>
            inner.FindForStaffAsync(disputeId, cancellationToken);

        public Task<StaffWork> ListWorkAsync(StaffMember staff, int limit, CancellationToken cancellationToken) =>
            inner.ListWorkAsync(staff, limit, cancellationToken);

        public Task<Dispute?> ClaimNextAsync(Guid agentId, DateTimeOffset now, CancellationToken cancellationToken) =>
            inner.ClaimNextAsync(agentId, now, cancellationToken);

        public Task<IReadOnlyList<Dispute>> ListDueForSweepAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
            inner.ListDueForSweepAsync(now, cancellationToken);

        public Task<IDisputeHold> HoldAsync(Guid disputeId, int expectedVersion, CancellationToken cancellationToken) =>
            inner.HoldAsync(disputeId, expectedVersion, cancellationToken);

        public async Task SaveAsync(CancellationToken cancellationToken)
        {
            await gate.ArriveAsync(cancellationToken);
            await inner.SaveAsync(cancellationToken);
        }
    }

    private async Task<Lodged> LodgeAsync(HttpClient client, string? key, string description)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/disputes")
        {
            Content = JsonContent.Create(new
            {
                transactionId = TransactionId,
                reason = "CashNotDispensed",
                description,
                amountMinor = (long?)null,
                hardship = false,
            }),
        };
        if (key is not null)
        {
            request.Headers.TryAddWithoutValidation(Header, key);
        }

        var response = await client.SendAsync(request, Token);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(Token);
        var lodged = new Lodged(
            response.StatusCode,
            json,
            response.Headers.ETag?.Tag ?? string.Empty,
            response.Headers.Location?.ToString(),
            response.Headers.TryGetValues("Idempotent-Replayed", out var replayed) && replayed.Single() == "true");

        if (lodged.Status == HttpStatusCode.Created)
        {
            lock (_lodged)
            {
                _lodged.Add((lodged.Id, lodged.ETag));
            }
        }

        return lodged;
    }

    private static async Task<int> OpenDisputesOnTheTransactionAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>(new Uri("/api/v1/disputes?view=active", UriKind.Relative), Token))
            .EnumerateArray()
            .Count(d => d.GetProperty("transactionId").GetString() == TransactionId);

    private sealed record Lodged(HttpStatusCode Status, JsonElement Json, string ETag, string? Location, bool Replayed)
    {
        public string Id => Json.GetProperty("summary").GetProperty("id").GetString()!;

        public string Reference => Json.GetProperty("summary").GetProperty("reference").GetString()!;
    }
}
