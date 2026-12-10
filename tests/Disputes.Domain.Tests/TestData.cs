namespace DisputePortal.Disputes.Domain.Tests;

/// <summary>Shared, readable test values. All data is fictional.</summary>
internal static class TestData
{
    /// <summary>Thursday 10 December 2026, 10:00 South African time.</summary>
    public static readonly DateTimeOffset Now = new(2026, 12, 10, 10, 0, 0, SouthAfricanCalendar.Offset);

    public static readonly Guid CustomerId = Guid.Parse("0193f1a2-0000-7000-8000-000000000001");
    public static readonly Guid AgentLerato = Guid.Parse("0193f1a2-0000-7000-8000-0000000000a1");
    public static readonly Guid AgentSipho = Guid.Parse("0193f1a2-0000-7000-8000-0000000000a2");
    public static readonly Guid SupervisorJohan = Guid.Parse("0193f1a2-0000-7000-8000-0000000000b1");

    public static DisputePolicy Policy { get; } = new(new DisputePolicyOptions());

    /// <summary>A posted card purchase of R250.00 from ten days ago.</summary>
    public static TransactionSnapshot CardPurchase(
        long cents = 25_000,
        TransactionStatus status = TransactionStatus.Posted,
        TransactionDirection direction = TransactionDirection.Debit,
        TransactionChannel channel = TransactionChannel.Card,
        DateTimeOffset? occurredAt = null,
        string? cardLast4 = "4417") =>
        new(
            TransactionId: "TXN-000184",
            AccountId: "ACC-1001",
            Amount: Money.Zar(cents),
            Direction: direction,
            Channel: channel,
            Status: status,
            OccurredAt: occurredAt ?? Now.AddDays(-10),
            MerchantName: "Ubuntu Coffee Co",
            CardLast4: cardLast4);

    public static Dispute SubmittedDispute(long cents = 25_000, DisputeReason reason = DisputeReason.DuplicateCharge) =>
        Dispute.Submit(
            Guid.CreateVersion7(Now),
            "DSP-2026-000123",
            CustomerId,
            CardPurchase(cents),
            reason,
            "I was charged twice for the same coffee.",
            Money.Zar(cents),
            Policy,
            Now);

    /// <summary>A dispute claimed by Lerato and in review.</summary>
    public static Dispute InReview(long cents = 25_000)
    {
        var dispute = SubmittedDispute(cents);
        dispute.Claim(AgentLerato, Now.AddHours(1));
        return dispute;
    }

    /// <summary>A dispute declined by Lerato.</summary>
    public static Dispute Declined()
    {
        var dispute = InReview();
        dispute.Decline(AgentLerato, "The merchant shows two separate orders.", Now.AddHours(2));
        return dispute;
    }
}
