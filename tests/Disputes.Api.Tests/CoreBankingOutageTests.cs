using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DisputePortal.Disputes.Application;
using DisputePortal.Disputes.Domain;
using DisputePortal.Disputes.Infrastructure.CoreBanking;
using DisputePortal.Disputes.Infrastructure.Tests;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace DisputePortal.Disputes.Api.Tests;

/// <summary>
/// When core banking can't answer, only what needs it waits: the client is told plainly and asked to try again
/// shortly, their disputes keep working, and lodging or a staff case lose only their extras.
/// </summary>
public sealed class CoreBankingOutageTests(PostgresDatabase database) : IAsyncLifetime
{
    private readonly CustomerApiFactory _api = new(database);
    private WebApplicationFactory<Program> _outage = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        // Core banking answers single lookups but not the list of transactions, as when its list query is overloaded.
        _outage = _api.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<ICoreBanking>(new ListDown(new SimulatedCoreBanking(TimeProvider.System)))));
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _outage.DisposeAsync();
        await _api.DisposeAsync();
    }

    [Fact]
    public async Task The_transaction_list_says_to_try_again_shortly_and_disputes_keep_working()
    {
        var client = CustomerApiFactory.AsClient(_outage.CreateClient(), CustomerApiFactory.DemoClient);

        var transactions = await client.GetAsync(new Uri("/api/v1/transactions", UriKind.Relative), Token);
        transactions.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        transactions.Headers.RetryAfter!.Delta.ShouldBe(TimeSpan.FromSeconds(30));
        (await transactions.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("detail").GetString()!.ShouldContain("Your disputes");

        (await client.GetAsync(new Uri("/api/v1/disputes", UriKind.Relative), Token)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_dispute_is_still_lodged_without_the_automatic_checks()
    {
        // A client of their own, so no other test's dispute can be on the same transaction.
        var client = CustomerApiFactory.AsClient(_outage.CreateClient(), Guid.CreateVersion7());

        var response = await client.PostAsJsonAsync(
            new Uri("/api/v1/disputes", UriKind.Relative),
            new { transactionId = ListDown.OwnTransaction, reason = "CancelledRecurringStillCharged", description = "I cancelled the gym in writing last month.", hardship = false },
            Token);

        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
        var timeline = (await response.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("timeline").EnumerateArray();
        timeline.ShouldNotContain(e => e.GetProperty("type").GetString() == "AutomaticChecksCompleted");
    }

    [Fact]
    public async Task A_staff_case_still_opens_and_says_the_other_payments_could_not_be_loaded()
    {
        var dispute = TestDisputes.New(cents: 25_000, customerId: CustomerApiFactory.DemoClient);
        await using (var context = database.CreateContext())
        {
            context.Disputes.Add(dispute);
            await context.SaveChangesAsync(Token);
        }

        var staff = _outage.CreateClient();
        staff.DefaultRequestHeaders.Add("X-Staff-Id", TestDisputes.AgentLerato.ToString());
        staff.DefaultRequestHeaders.Add("X-Staff-Role", "Agent");
        var response = await staff.GetAsync(new Uri($"/api/v1/staff/disputes/{dispute.Id}", UriKind.Relative), Token);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("sameMerchant").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    /// <summary>
    /// Answers single lookups but not lists. Besides the demo client's ledger, every other client has one debit order,
    /// so a test can lodge a dispute no other test can collide with.
    /// </summary>
    private sealed class ListDown(ICoreBanking inner) : ICoreBanking
    {
        public const string OwnTransaction = "TXN-OUTAGE-0001";

        public Task<CustomerProfile?> FindCustomerAsync(Guid customerId, CancellationToken cancellationToken) =>
            inner.FindCustomerAsync(customerId, cancellationToken);

        public Task<IReadOnlyList<TransactionSnapshot>> ListTransactionsAsync(Guid customerId, CancellationToken cancellationToken) =>
            throw new CoreBankingUnavailableException();

        public Task<TransactionSnapshot?> FindTransactionAsync(Guid customerId, string transactionId, CancellationToken cancellationToken) =>
            transactionId == OwnTransaction
                ? Task.FromResult<TransactionSnapshot?>(new TransactionSnapshot(
                    OwnTransaction, "ACC-9001", Money.Zar(35_000), TransactionDirection.Debit, TransactionChannel.DebitOrder,
                    TransactionStatus.Posted, DateTimeOffset.UtcNow.AddDays(-5), "Kasi Gym membership", null))
                : inner.FindTransactionAsync(customerId, transactionId, cancellationToken);
    }
}
