using DisputePortal.Disputes.Application;
using DisputePortal.Disputes.Domain;
using DisputePortal.Disputes.Infrastructure.CoreBanking;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;

namespace DisputePortal.Disputes.Infrastructure.Tests.CoreBanking;

/// <summary>
/// A short cache in front of core banking: page loads within a minute don't reach it again, but lodging always reads
/// the transaction fresh, and a failure is never remembered.
/// </summary>
public sealed class CachedCoreBankingTests
{
    private static readonly Guid Client = SimulatedCoreBanking.DemoCustomerId;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_second_page_load_is_answered_from_the_cache_with_the_same_data()
    {
        var bank = new Counting(new SimulatedCoreBanking(TimeProvider.System));
        var cached = Cached(bank);

        var first = await cached.ListTransactionsAsync(Client, Token);
        var second = await cached.ListTransactionsAsync(Client, Token);
        (await cached.FindCustomerAsync(Client, Token)).ShouldBe(await bank.Inner.FindCustomerAsync(Client, Token));
        await cached.FindCustomerAsync(Client, Token);

        second.ShouldBe(first);
        second.ShouldBe(await bank.Inner.ListTransactionsAsync(Client, Token));
        bank.Lists.ShouldBe(1);
        bank.Profiles.ShouldBe(1);
    }

    [Fact]
    public async Task The_transaction_a_dispute_is_lodged_on_is_always_read_fresh()
    {
        var bank = new Counting(new SimulatedCoreBanking(TimeProvider.System));
        var cached = Cached(bank);

        await cached.FindTransactionAsync(Client, "TXN-D001-0102", Token);
        await cached.FindTransactionAsync(Client, "TXN-D001-0102", Token);

        bank.Lookups.ShouldBe(2);
    }

    [Fact]
    public async Task A_failure_is_not_remembered()
    {
        var bank = new Counting(new SimulatedCoreBanking(TimeProvider.System)) { FailNextList = true };
        var cached = Cached(bank);

        await Should.ThrowAsync<CoreBankingUnavailableException>(() => cached.ListTransactionsAsync(Client, Token));
        (await cached.ListTransactionsAsync(Client, Token)).ShouldNotBeEmpty();

        bank.Lists.ShouldBe(2);
    }

    [Fact]
    public async Task Each_client_has_their_own_entries()
    {
        var bank = new Counting(new SimulatedCoreBanking(TimeProvider.System));
        var cached = Cached(bank);

        await cached.ListTransactionsAsync(Client, Token);
        (await cached.ListTransactionsAsync(Guid.CreateVersion7(), Token)).ShouldBeEmpty();

        bank.Lists.ShouldBe(2);
    }

    private static CachedCoreBanking Cached(ICoreBanking inner)
    {
        var services = new ServiceCollection();
        services.AddHybridCache();
        var cache = services.BuildServiceProvider().GetRequiredService<HybridCache>();
        return new CachedCoreBanking(inner, cache, new CoreBankingOptions());
    }

    /// <summary>Counts what reaches core banking, and can fail the next list once.</summary>
    internal sealed class Counting(ICoreBanking inner) : ICoreBanking
    {
        private int _lists;
        private int _profiles;
        private int _lookups;

        public ICoreBanking Inner => inner;

        public bool FailNextList { get; set; }

        public int Lists => _lists;

        public int Profiles => _profiles;

        public int Lookups => _lookups;

        public Task<CustomerProfile?> FindCustomerAsync(Guid customerId, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _profiles);
            return inner.FindCustomerAsync(customerId, cancellationToken);
        }

        public Task<IReadOnlyList<TransactionSnapshot>> ListTransactionsAsync(Guid customerId, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _lists);
            if (FailNextList)
            {
                FailNextList = false;
                throw new CoreBankingUnavailableException();
            }

            return inner.ListTransactionsAsync(customerId, cancellationToken);
        }

        public Task<TransactionSnapshot?> FindTransactionAsync(Guid customerId, string transactionId, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _lookups);
            return inner.FindTransactionAsync(customerId, transactionId, cancellationToken);
        }
    }
}
