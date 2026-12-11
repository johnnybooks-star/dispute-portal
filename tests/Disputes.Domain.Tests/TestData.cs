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
    public static readonly Guid ConsultantThandi = Guid.Parse("0193f1a2-0000-7000-8000-0000000000c1");

    /// <summary>The explanation an agent gives when declining: the reasons, and what was looked at.</summary>
    public static readonly DeclineExplanation Explanation = new(
        "The merchant shows two separate orders.", "The merchant's order history and your card statement.");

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
        dispute.Decline(AgentLerato, Explanation, Policy, Now.AddHours(2));
        return dispute;
    }

    /// <summary>
    /// A R7,500 dispute (above the approval threshold) brought to the given status the way it happens in real life:
    /// Lerato works the case and Johan is the supervisor. Every step happens within the first day.
    /// </summary>
    public static Dispute InStatus(DisputeStatus status)
    {
        const long cents = 750_000;
        var dispute = SubmittedDispute(cents);

        switch (status)
        {
            case DisputeStatus.Submitted:
                break;
            case DisputeStatus.InReview:
                dispute.Claim(AgentLerato, Now.AddHours(1));
                break;
            case DisputeStatus.AwaitingClientInfo:
                dispute.Claim(AgentLerato, Now.AddHours(1));
                dispute.RequestInformation(AgentLerato, "Do you have the till slip?", Policy, Now.AddHours(2));
                break;
            case DisputeStatus.PendingApproval:
                dispute.Claim(AgentLerato, Now.AddHours(1));
                dispute.Uphold(AgentLerato, Policy, Now.AddHours(2));
                break;
            case DisputeStatus.Upheld:
                dispute.Claim(AgentLerato, Now.AddHours(1));
                dispute.Uphold(AgentLerato, Policy, Now.AddHours(2));
                dispute.ApproveCredit(SupervisorJohan, Now.AddHours(3));
                break;
            case DisputeStatus.Declined:
                dispute.Claim(AgentLerato, Now.AddHours(1));
                dispute.Decline(AgentLerato, Explanation, Policy, Now.AddHours(2));
                break;
            case DisputeStatus.Appealed:
                dispute.Claim(AgentLerato, Now.AddHours(1));
                dispute.Decline(AgentLerato, Explanation, Policy, Now.AddHours(2));
                dispute.Appeal("The merchant confirmed it was one order.", Policy, Now.AddHours(3));
                break;
            case DisputeStatus.Withdrawn:
                dispute.Withdraw(Now.AddHours(1));
                break;
            case DisputeStatus.Closed:
                dispute.Claim(AgentLerato, Now.AddHours(1));
                dispute.Uphold(AgentLerato, Policy, Now.AddHours(2));
                dispute.ApproveCredit(SupervisorJohan, Now.AddHours(3));
                dispute.CompleteResolution(DisputeOutcome.Refunded, Now.AddHours(4));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(status), status, null);
        }

        dispute.Status.ShouldBe(status);
        return dispute;
    }
}
