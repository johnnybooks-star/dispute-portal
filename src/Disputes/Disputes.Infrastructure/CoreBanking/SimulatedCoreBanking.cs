using DisputePortal.Disputes.Application;
using DisputePortal.Disputes.Domain;

namespace DisputePortal.Disputes.Infrastructure.CoreBanking;

/// <summary>
/// A stand-in for core banking with one fictional client and their transactions, so the portal can be run and judged
/// without a bank behind it. It sits behind <see cref="ICoreBanking"/>; a real adapter would call core banking over
/// gRPC instead.
/// </summary>
/// <remarks>
/// Transactions are dated relative to today in South Africa, so the rules behave the same whenever the demo runs: a
/// pending purchase from yesterday, a double charge, a debit order past its 60-day limit, a card payment past 120 days,
/// a scam payment, money received and a transfer between the client's own accounts. Every name and number is invented.
/// </remarks>
public sealed class SimulatedCoreBanking(TimeProvider clock) : ICoreBanking
{
    /// <summary>The fictional client the demo signs in as.</summary>
    public static readonly Guid DemoCustomerId = Guid.Parse("0193f1a2-5a1e-7000-8000-00000000d001");

    public const string DemoFirstName = "Thandiwe";

    private const string Everyday = "ACC-1001";
    private const string Savings = "ACC-1002";
    private const string Card = "4417";

    // Days ago, then the transaction. Ids are stable, so a dispute keeps pointing at the same transaction.
    private static readonly (int DaysAgo, string Id, string Account, long Cents, TransactionDirection Direction,
        TransactionChannel Channel, TransactionStatus Status, string Description)[] Ledger =
    [
        (1, "TXN-D001-0101", Everyday, 4_500, TransactionDirection.Debit, TransactionChannel.Card, TransactionStatus.Pending, "Ubuntu Coffee Co"),
        (3, "TXN-D001-0102", Everyday, 129_900, TransactionDirection.Debit, TransactionChannel.Card, TransactionStatus.Posted, "Mzansi Online Store"),
        (3, "TXN-D001-0103", Everyday, 129_900, TransactionDirection.Debit, TransactionChannel.Card, TransactionStatus.Posted, "Mzansi Online Store"),
        (6, "TXN-D001-0104", Everyday, 19_900, TransactionDirection.Debit, TransactionChannel.Card, TransactionStatus.Posted, "StreamFlix subscription"),
        (8, "TXN-D001-0105", Everyday, 100_000, TransactionDirection.Debit, TransactionChannel.Atm, TransactionStatus.Posted, "ATM withdrawal, Rosebank Mall"),
        (10, "TXN-D001-0106", Everyday, 650_000, TransactionDirection.Debit, TransactionChannel.Eft, TransactionStatus.Posted, "Payment to N. Mokoena, rent"),
        (12, "TXN-D001-0107", Everyday, 1_850_000, TransactionDirection.Credit, TransactionChannel.Eft, TransactionStatus.Posted, "Salary, Ubuntu Logistics"),
        (15, "TXN-D001-0108", Everyday, 200_000, TransactionDirection.Debit, TransactionChannel.InternalTransfer, TransactionStatus.Posted, "Transfer to savings"),
        (20, "TXN-D001-0109", Everyday, 35_000, TransactionDirection.Debit, TransactionChannel.DebitOrder, TransactionStatus.Posted, "Kasi Gym membership"),
        (25, "TXN-D001-0110", Everyday, 6_000, TransactionDirection.Debit, TransactionChannel.Card, TransactionStatus.Posted, "City Parking, Braamfontein"),
        (30, "TXN-D001-0111", Everyday, 84_250, TransactionDirection.Debit, TransactionChannel.Card, TransactionStatus.Posted, "Fresh Grocer"),
        (40, "TXN-D001-0112", Everyday, 12_000, TransactionDirection.Debit, TransactionChannel.Card, TransactionStatus.Posted, "Bookworm Cafe"),
        (45, "TXN-D001-0113", Everyday, 249_900, TransactionDirection.Debit, TransactionChannel.Card, TransactionStatus.Posted, "Gadget Hub online"),
        (50, "TXN-D001-0114", Everyday, 65_000, TransactionDirection.Debit, TransactionChannel.Card, TransactionStatus.Posted, "Petrol Express, Midrand"),
        (75, "TXN-D001-0115", Everyday, 42_000, TransactionDirection.Debit, TransactionChannel.DebitOrder, TransactionStatus.Posted, "Lifestyle Cover insurance"),
        (130, "TXN-D001-0116", Everyday, 385_000, TransactionDirection.Debit, TransactionChannel.Card, TransactionStatus.Posted, "Coastal Airlines"),
        (32, "TXN-D001-0117", Savings, 50_000, TransactionDirection.Credit, TransactionChannel.InternalTransfer, TransactionStatus.Posted, "Transfer from everyday account"),
        // Last month's StreamFlix payment, so a "cancelled but still charged" dispute has an earlier payment to find.
        (36, "TXN-D001-0118", Everyday, 19_900, TransactionDirection.Debit, TransactionChannel.Card, TransactionStatus.Posted, "StreamFlix subscription"),
    ];

    public Task<CustomerProfile?> FindCustomerAsync(Guid customerId, CancellationToken cancellationToken) =>
        Task.FromResult(customerId == DemoCustomerId ? new CustomerProfile(DemoCustomerId, DemoFirstName) : null);

    public Task<IReadOnlyList<TransactionSnapshot>> ListTransactionsAsync(Guid customerId, CancellationToken cancellationToken)
    {
        IReadOnlyList<TransactionSnapshot> transactions = customerId == DemoCustomerId
            ? [.. Ledger.Select(Snapshot).OrderByDescending(t => t.OccurredAt).ThenBy(t => t.TransactionId, StringComparer.Ordinal)]
            : [];
        return Task.FromResult(transactions);
    }

    public async Task<TransactionSnapshot?> FindTransactionAsync(Guid customerId, string transactionId, CancellationToken cancellationToken) =>
        (await ListTransactionsAsync(customerId, cancellationToken))
            .FirstOrDefault(t => string.Equals(t.TransactionId, transactionId, StringComparison.Ordinal));

    /// <summary>The transaction, dated at 10:00 South African time the given number of days before today.</summary>
    private TransactionSnapshot Snapshot(
        (int DaysAgo, string Id, string Account, long Cents, TransactionDirection Direction, TransactionChannel Channel,
            TransactionStatus Status, string Description) entry)
    {
        var day = SouthAfricanCalendar.DateOf(clock.GetUtcNow()).AddDays(-entry.DaysAgo);
        var occurredAt = new DateTimeOffset(day.ToDateTime(new TimeOnly(10, 0)), SouthAfricanCalendar.Offset);

        return new TransactionSnapshot(
            entry.Id,
            entry.Account,
            Money.Zar(entry.Cents),
            entry.Direction,
            entry.Channel,
            entry.Status,
            occurredAt,
            entry.Description,
            entry.Channel == TransactionChannel.Card ? Card : null);
    }
}
