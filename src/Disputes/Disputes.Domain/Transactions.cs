namespace DisputePortal.Disputes.Domain;

/// <summary>How the money moved. Determines which dispute reasons apply.</summary>
public enum TransactionChannel
{
    Card,
    Eft,
    DebitOrder,
    Atm,

    /// <summary>Money moved between the client's own accounts. Never disputable.</summary>
    InternalTransfer,
}

public enum TransactionDirection
{
    Debit,
    Credit,
}

public enum TransactionStatus
{
    /// <summary>Authorised but not yet cleared. The amount can still change, so it cannot be disputed yet.</summary>
    Pending,
    Posted,
}

/// <summary>
/// The transaction as core banking described it when the dispute was lodged. Core banking owns transactions; the
/// portal keeps this copy so the dispute still shows what the client saw, even if the source record changes later.
/// </summary>
/// <param name="TransactionId">Core banking's identifier for the transaction.</param>
/// <param name="AccountId">The account the transaction belongs to.</param>
/// <param name="Amount">Always positive; <paramref name="Direction"/> says which way the money moved.</param>
/// <param name="Direction">Debit (money out) or credit (money in).</param>
/// <param name="Channel">How the money moved.</param>
/// <param name="Status">Pending or posted.</param>
/// <param name="OccurredAt">When the transaction happened.</param>
/// <param name="MerchantName">Merchant or counterparty name as shown on the statement.</param>
/// <param name="CardLast4">
/// Last four digits of the card, for card transactions. Full card numbers are never stored, which keeps the system
/// out of PCI DSS cardholder-data scope.
/// </param>
public sealed record TransactionSnapshot(
    string TransactionId,
    string AccountId,
    Money Amount,
    TransactionDirection Direction,
    TransactionChannel Channel,
    TransactionStatus Status,
    DateTimeOffset OccurredAt,
    string MerchantName,
    string? CardLast4)
{
    // Used by the persistence layer, which sets each property when loading the stored JSON.
    private TransactionSnapshot()
        : this(string.Empty, string.Empty, default, default, default, default, default, string.Empty, null)
    {
    }
}
