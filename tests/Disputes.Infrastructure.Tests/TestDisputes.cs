using DisputePortal.Disputes.Domain;
using Npgsql;

namespace DisputePortal.Disputes.Infrastructure.Tests;

/// <summary>Fictional disputes and people for the database tests. Every dispute gets its own transaction.</summary>
internal static class TestDisputes
{
    public static readonly Guid CustomerId = Guid.Parse("0193f1a2-0000-7000-8000-000000000001");
    public static readonly Guid AgentLerato = Guid.Parse("0193f1a2-0000-7000-8000-0000000000a1");
    public static readonly Guid AgentSipho = Guid.Parse("0193f1a2-0000-7000-8000-0000000000a2");
    public static readonly Guid SupervisorJohan = Guid.Parse("0193f1a2-0000-7000-8000-0000000000b1");
    public static readonly Guid ConsultantThandi = Guid.Parse("0193f1a2-0000-7000-8000-0000000000c1");

    public static readonly DeclineExplanation Explanation = new(
        "The merchant shows two separate orders.", "The merchant's order history and your card statement.");

    public static DisputePolicy Policy { get; } = new(new DisputePolicyOptions());

    /// <summary>
    /// The current time in South African time, cut to whole microseconds like PostgreSQL stores it, so values compare
    /// equal after a round trip. Real time matters here: monthly partitions are created relative to the database clock.
    /// </summary>
    public static DateTimeOffset Now
    {
        get
        {
            var now = DateTimeOffset.UtcNow;
            return new DateTimeOffset(now.Ticks - (now.Ticks % TimeSpan.TicksPerMicrosecond), TimeSpan.Zero)
                .ToOffset(SouthAfricanCalendar.Offset);
        }
    }

    /// <summary>A newly submitted dispute about a card purchase from ten days before <paramref name="at"/>.</summary>
    public static Dispute New(
        string? transactionId = null, DateTimeOffset? at = null, long cents = 25_000, ClientContact? contact = null,
        Guid? customerId = null, SubmissionKey? submissionKey = null)
    {
        var now = at ?? Now;
        var transaction = new TransactionSnapshot(
            TransactionId: transactionId ?? NewTransactionId(),
            AccountId: "ACC-1001",
            Amount: Money.Zar(cents),
            Direction: TransactionDirection.Debit,
            Channel: TransactionChannel.Card,
            Status: TransactionStatus.Posted,
            OccurredAt: now.AddDays(-10),
            MerchantName: "Ubuntu Coffee Co",
            CardLast4: "4417");

        return Dispute.Submit(
            Guid.CreateVersion7(now),
            $"DSP-TEST-{Guid.NewGuid():N}",
            customerId ?? CustomerId,
            transaction,
            DisputeReason.DuplicateCharge,
            "I was charged twice for the same coffee.",
            Money.Zar(cents),
            Policy,
            now,
            contact,
            submissionKey);
    }

    public static string NewTransactionId() => $"TXN-{Guid.NewGuid():N}";

    public static NpgsqlParameter Id(Guid value) => new("id", value);
}
