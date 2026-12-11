namespace DisputePortal.Disputes.Domain;

/// <summary>Why the client disputes a transaction. Drives the SLA, the channels it applies to and how money is returned.</summary>
public enum DisputeReason
{
    /// <summary>"I don't recognise this transaction."</summary>
    UnauthorisedOrFraud,
    DuplicateCharge,
    IncorrectAmount,
    GoodsOrServicesNotReceived,
    CancelledRecurringStillCharged,
    CashNotDispensed,

    /// <summary>
    /// "I was tricked into paying someone": the client made the payment, but a scammer deceived them. There is no
    /// chargeback for this; the bank asks the receiving bank to recall the money, and speed matters most.
    /// </summary>
    AuthorisedPaymentScam,
}

/// <summary>How much provisional credit a reason allows while the dispute is investigated.</summary>
public enum ProvisionalCredit
{
    None,

    /// <summary>Only the difference between what was charged and what should have been charged.</summary>
    Difference,

    Full,
}

/// <summary>The rules for one dispute reason.</summary>
/// <param name="Channels">Transaction channels the reason can be used for.</param>
/// <param name="ResolutionDays">Calendar days to resolve the dispute, moved to the next business day if needed.</param>
/// <param name="ChargebackEligible">Whether a chargeback can be raised with the card scheme.</param>
/// <param name="ProvisionalCredit">Whether money is returned while the dispute is investigated.</param>
public sealed record ReasonRule(
    IReadOnlySet<TransactionChannel> Channels,
    int ResolutionDays,
    bool ChargebackEligible,
    ProvisionalCredit ProvisionalCredit);
