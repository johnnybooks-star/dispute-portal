using DisputePortal.Disputes.Application;
using DisputePortal.Disputes.Domain;
using Microsoft.Extensions.Caching.Hybrid;

namespace DisputePortal.Disputes.Infrastructure.CoreBanking;

/// <summary>
/// A short cache in front of core banking, so a client moving between pages doesn't reach it again within a minute,
/// and a brief outage is covered for anyone who loaded their transactions just before it. In memory on each API
/// instance and, when configured, shared through Valkey.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>The profile and the transaction list are cached; the transaction a dispute is lodged on is always read
/// fresh, so a decision is never made on a stale status.</item>
/// <item>A failure is never cached: the next request tries core banking again.</item>
/// <item>Entries are this class's own plain records, mapped explicitly, so what is stored never depends on how the
/// domain's types are constructed.</item>
/// <item>The shared cache holds personal data for at most the durations in <see cref="CoreBankingOptions"/>, in a
/// Valkey that keeps nothing on disk, reached with its own user that can see only the API's keys.</item>
/// </list>
/// </remarks>
internal sealed class CachedCoreBanking(ICoreBanking inner, HybridCache cache, CoreBankingOptions options) : ICoreBanking
{
    private static readonly string[] Tags = ["core-banking"];

    public async Task<CustomerProfile?> FindCustomerAsync(Guid customerId, CancellationToken cancellationToken)
    {
        if (options.CacheProfileFor <= TimeSpan.Zero)
        {
            return await inner.FindCustomerAsync(customerId, cancellationToken);
        }

        var entry = await cache.GetOrCreateAsync(
            $"core-banking:profile:{customerId:N}",
            async token => await inner.FindCustomerAsync(customerId, token) is { } profile ? new CachedProfile(profile.FirstName) : null,
            For(options.CacheProfileFor),
            Tags,
            cancellationToken);
        return entry is null ? null : new CustomerProfile(customerId, entry.FirstName);
    }

    public async Task<IReadOnlyList<TransactionSnapshot>> ListTransactionsAsync(Guid customerId, CancellationToken cancellationToken)
    {
        if (options.CacheTransactionsFor <= TimeSpan.Zero)
        {
            return await inner.ListTransactionsAsync(customerId, cancellationToken);
        }

        var entries = await cache.GetOrCreateAsync(
            $"core-banking:transactions:{customerId:N}",
            async token => (await inner.ListTransactionsAsync(customerId, token)).Select(CachedTransaction.From).ToArray(),
            For(options.CacheTransactionsFor),
            Tags,
            cancellationToken);
        return [.. entries.Select(e => e.ToSnapshot())];
    }

    public Task<TransactionSnapshot?> FindTransactionAsync(Guid customerId, string transactionId, CancellationToken cancellationToken) =>
        inner.FindTransactionAsync(customerId, transactionId, cancellationToken);

    private static HybridCacheEntryOptions For(TimeSpan duration) => new() { Expiration = duration, LocalCacheExpiration = duration };

    internal sealed record CachedProfile(string FirstName);

    internal sealed record CachedTransaction(
        string TransactionId,
        string AccountId,
        long AmountMinor,
        string Currency,
        TransactionDirection Direction,
        TransactionChannel Channel,
        TransactionStatus Status,
        DateTimeOffset OccurredAt,
        string MerchantName,
        string? CardLast4)
    {
        public static CachedTransaction From(TransactionSnapshot t) => new(
            t.TransactionId, t.AccountId, t.Amount.Minor, t.Amount.Currency, t.Direction, t.Channel, t.Status, t.OccurredAt,
            t.MerchantName, t.CardLast4);

        public TransactionSnapshot ToSnapshot() => new(
            TransactionId, AccountId, new Money(AmountMinor, Currency), Direction, Channel, Status, OccurredAt, MerchantName, CardLast4);
    }
}
