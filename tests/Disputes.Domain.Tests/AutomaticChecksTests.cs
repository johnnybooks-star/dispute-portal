using static DisputePortal.Disputes.Domain.Tests.TestData;

namespace DisputePortal.Disputes.Domain.Tests;

/// <summary>
/// The checks the system runs on the client's own transactions when a dispute is lodged, so the consultant starts with
/// the evidence already gathered and the client can see what was looked at.
/// </summary>
public sealed class AutomaticChecksTests
{
    private static readonly DateTimeOffset Disputed = new(2026, 12, 7, 14, 0, 0, SouthAfricanCalendar.Offset);

    private static TransactionSnapshot Payment(string id, string merchant, long cents, DateTimeOffset at,
        TransactionDirection direction = TransactionDirection.Debit) =>
        new(id, "ACC-1001", Money.Zar(cents), direction, TransactionChannel.Card, TransactionStatus.Posted, at, merchant, "4417");

    private static readonly TransactionSnapshot Shoes = Payment("TXN-2", "Mzansi Online Store", 129_900, Disputed);

    [Fact]
    public void A_duplicate_charge_finds_the_matching_payment_and_says_so()
    {
        TransactionSnapshot[] history =
        [
            Shoes,
            Payment("TXN-1", "Mzansi Online Store", 129_900, Disputed.AddHours(-3)),
            Payment("TXN-3", "Fresh Grocer", 129_900, Disputed.AddHours(-1)),
        ];

        AutomaticChecks.For(Shoes, DisputeReason.DuplicateCharge, history).ShouldBe(
            "We found another payment for the same amount to Mzansi Online Store on 7 December 2026. "
            + "We've added it to your dispute, so you don't need to send it to us.");
    }

    [Fact]
    public void A_duplicate_charge_ignores_payments_that_differ_in_amount_merchant_direction_or_are_days_apart()
    {
        TransactionSnapshot[] history =
        [
            Shoes,
            Payment("TXN-4", "Mzansi Online Store", 129_800, Disputed.AddHours(-2)),
            Payment("TXN-5", "Mzansi Online Store", 129_900, Disputed.AddDays(-5)),
            Payment("TXN-6", "Mzansi Online Store", 129_900, Disputed.AddHours(-2), TransactionDirection.Credit),
        ];

        AutomaticChecks.For(Shoes, DisputeReason.DuplicateCharge, history).ShouldBe(
            "We looked for a second payment for the same amount to Mzansi Online Store around the same date and didn't "
            + "find one in your accounts. A consultant will check the merchant's records.");
    }

    [Fact]
    public void A_cancelled_subscription_lists_the_earlier_payments_as_evidence_of_a_regular_payment()
    {
        var latest = Payment("TXN-9", "StreamFlix subscription", 19_900, Disputed);
        TransactionSnapshot[] history =
        [
            latest,
            Payment("TXN-8", "StreamFlix subscription", 19_900, Disputed.AddDays(-30)),
            Payment("TXN-7", "streamflix subscription", 19_900, Disputed.AddDays(-61)),
            Payment("TXN-10", "StreamFlix subscription", 19_900, Disputed.AddDays(30)),
        ];

        AutomaticChecks.For(latest, DisputeReason.CancelledRecurringStillCharged, history).ShouldBe(
            "We found 2 earlier payments to StreamFlix subscription, the latest on 7 November 2026, which shows it's a "
            + "regular payment. A consultant will ask the merchant for its record of your cancellation.");
    }

    [Fact]
    public void One_earlier_payment_is_named_with_its_date()
    {
        var latest = Payment("TXN-9", "Kasi Gym membership", 35_000, Disputed);
        var earlier = Payment("TXN-8", "Kasi Gym membership", 35_000, Disputed.AddDays(-31));

        AutomaticChecks.For(latest, DisputeReason.CancelledRecurringStillCharged, [latest, earlier]).ShouldBe(
            "We found an earlier payment to Kasi Gym membership on 6 November 2026, which shows it's a regular payment. "
            + "A consultant will ask the merchant for its record of your cancellation.");
    }

    [Fact]
    public void A_cancelled_subscription_with_no_earlier_payment_says_what_happens_next()
    {
        var only = Payment("TXN-9", "StreamFlix subscription", 19_900, Disputed);

        AutomaticChecks.For(only, DisputeReason.CancelledRecurringStillCharged, [only]).ShouldBe(
            "This is the only payment to StreamFlix subscription we can see in your recent transactions. A consultant "
            + "will ask the merchant for its record of your cancellation.");
    }

    [Theory]
    [InlineData(DisputeReason.UnauthorisedOrFraud)]
    [InlineData(DisputeReason.IncorrectAmount)]
    [InlineData(DisputeReason.GoodsOrServicesNotReceived)]
    [InlineData(DisputeReason.CashNotDispensed)]
    [InlineData(DisputeReason.AuthorisedPaymentScam)]
    public void Reasons_without_a_check_in_the_client_s_transactions_record_nothing(DisputeReason reason)
    {
        // For a payment the client says they didn't make, earlier payments to the same merchant could read as an
        // accusation, so the check is left to the consultant, who sees the transactions anyway.
        AutomaticChecks.For(Shoes, reason, [Shoes, Payment("TXN-1", "Mzansi Online Store", 129_900, Disputed.AddHours(-3))])
            .ShouldBeNull();
    }

    [Fact]
    public void The_findings_are_recorded_on_the_timeline_by_the_system_and_kept_out_of_the_audit_trail_as_text()
    {
        var dispute = SubmittedDispute();
        var version = dispute.Version;

        dispute.RecordAutomaticChecks("We found another payment.", Now.AddSeconds(1));

        var recorded = dispute.Events[^1];
        recorded.Type.ShouldBe(DisputeEventTypes.AutomaticChecksCompleted);
        recorded.ActorType.ShouldBe(ActorType.System);
        recorded.Channel.ShouldBe(ContactChannel.Automated);
        recorded.Data["checks"].ShouldBe("We found another payment.");
        DisputeEvent.FreeTextKeys.ShouldContain("checks");
        dispute.Status.ShouldBe(DisputeStatus.Submitted);
        dispute.Version.ShouldBe(version + 1);
        ClientWording.EventTitle(DisputeEventTypes.AutomaticChecksCompleted).ShouldBe("We checked your transactions");
    }

    [Fact]
    public void The_checks_are_recorded_once_and_only_before_anyone_has_picked_up_the_dispute()
    {
        var dispute = SubmittedDispute();
        dispute.RecordAutomaticChecks("First.", Now.AddSeconds(1));

        Should.Throw<InvalidOperationException>(() => dispute.RecordAutomaticChecks("Second.", Now.AddSeconds(2)));
        Should.Throw<InvalidOperationException>(() => InReview().RecordAutomaticChecks("Late.", Now.AddDays(1)));
    }
}
