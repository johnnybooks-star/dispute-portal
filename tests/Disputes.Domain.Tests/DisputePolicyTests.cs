namespace DisputePortal.Disputes.Domain.Tests;

/// <summary>Eligibility rules, reasons per channel and due dates.</summary>
public sealed class DisputePolicyTests
{
    private readonly DisputePolicy _policy = TestData.Policy;

    [Fact]
    public void A_posted_card_purchase_inside_the_window_is_eligible() =>
        _policy.CheckEligibility(TestData.CardPurchase(), TestData.Now).ShouldBeEmpty();

    [Fact]
    public void A_pending_transaction_is_not_eligible() =>
        Codes(_policy.CheckEligibility(TestData.CardPurchase(status: TransactionStatus.Pending), TestData.Now))
            .ShouldBe([DisputePolicy.TransactionPending]);

    [Fact]
    public void A_transaction_exactly_120_days_old_is_still_eligible() =>
        _policy.CheckEligibility(TestData.CardPurchase(occurredAt: TestData.Now.AddDays(-120)), TestData.Now).ShouldBeEmpty();

    [Fact]
    public void A_transaction_older_than_120_days_is_not_eligible()
    {
        var violations = _policy.CheckEligibility(
            TestData.CardPurchase(occurredAt: TestData.Now.AddDays(-120).AddSeconds(-1)), TestData.Now);

        Codes(violations).ShouldBe([DisputePolicy.OutsideDisputeWindow]);
        violations[0].Message.ShouldBe("Transactions older than 120 days can't be disputed online. Please call us.");
    }

    [Theory]
    [InlineData(TransactionDirection.Credit, TransactionChannel.Eft)]
    [InlineData(TransactionDirection.Debit, TransactionChannel.InternalTransfer)]
    public void Credits_and_transfers_between_own_accounts_are_not_eligible(
        TransactionDirection direction, TransactionChannel channel) =>
        Codes(_policy.CheckEligibility(TestData.CardPurchase(direction: direction, channel: channel), TestData.Now))
            .ShouldBe([DisputePolicy.NotADisputableDebit]);

    [Fact]
    public void An_open_dispute_on_the_same_transaction_is_named_in_the_message()
    {
        var violations = _policy.CheckEligibility(TestData.CardPurchase(), TestData.Now, openDisputeReference: "DSP-2026-000123");

        Codes(violations).ShouldBe([DisputePolicy.OpenDisputeExists]);
        violations[0].Message.ShouldBe("You already have an open dispute for this transaction (DSP-2026-000123).");
    }

    [Theory]
    [InlineData(25_000, null)]
    [InlineData(1, null)]
    [InlineData(25_001, DisputePolicy.AmountExceedsTransaction)]
    [InlineData(0, DisputePolicy.AmountNotPositive)]
    [InlineData(-100, DisputePolicy.AmountNotPositive)]
    public void The_disputed_amount_must_be_positive_and_no_more_than_the_transaction(long cents, string? expectedCode)
    {
        var codes = Codes(_policy.CheckEligibility(TestData.CardPurchase(cents: 25_000), TestData.Now, requestedAmount: Money.Zar(cents)));

        if (expectedCode is null)
        {
            codes.ShouldBeEmpty();
        }
        else
        {
            codes.ShouldBe([expectedCode]);
        }
    }

    [Fact]
    public void An_amount_in_another_currency_is_rejected() =>
        Codes(_policy.CheckEligibility(TestData.CardPurchase(), TestData.Now, requestedAmount: new Money(100, "USD")))
            .ShouldBe([DisputePolicy.AmountExceedsTransaction]);

    [Fact]
    public void Every_failing_rule_is_reported_at_once() =>
        Codes(_policy.CheckEligibility(
                TestData.CardPurchase(status: TransactionStatus.Pending, occurredAt: TestData.Now.AddDays(-200)),
                TestData.Now,
                openDisputeReference: "DSP-2026-000123"))
            .ShouldBe([DisputePolicy.TransactionPending, DisputePolicy.OutsideDisputeWindow, DisputePolicy.OpenDisputeExists]);

    [Fact]
    public void Atm_withdrawals_can_only_be_disputed_as_cash_not_dispensed() =>
        _policy.ReasonsFor(TransactionChannel.Atm).ShouldBe([DisputeReason.CashNotDispensed]);

    [Fact]
    public void Transfers_between_own_accounts_have_no_dispute_reasons() =>
        _policy.ReasonsFor(TransactionChannel.InternalTransfer).ShouldBeEmpty();

    [Fact]
    public void Card_transactions_offer_every_card_reason() =>
        _policy.ReasonsFor(TransactionChannel.Card).ShouldBe(
        [
            DisputeReason.UnauthorisedOrFraud, DisputeReason.DuplicateCharge, DisputeReason.IncorrectAmount,
            DisputeReason.GoodsOrServicesNotReceived, DisputeReason.CancelledRecurringStillCharged,
        ]);

    [Fact]
    public void Resolution_is_due_after_the_reason_s_calendar_days() =>
        // Thursday 10 December plus 30 days is Saturday 9 January, which moves to Monday 11 January.
        _policy.ResolutionDueAt(DisputeReason.DuplicateCharge, TestData.Now)
            .ShouldBe(new DateTimeOffset(2027, 1, 11, 10, 0, 0, SouthAfricanCalendar.Offset));

    [Fact]
    public void Cash_not_dispensed_is_resolved_faster() =>
        // Plus 10 days is Sunday 20 December, which moves to Monday 21 December.
        _policy.ResolutionDueAt(DisputeReason.CashNotDispensed, TestData.Now)
            .ShouldBe(new DateTimeOffset(2026, 12, 21, 10, 0, 0, SouthAfricanCalendar.Offset));

    [Fact]
    public void The_client_gets_five_business_days_to_answer_a_question() =>
        // Fri 11, Mon 14, Tue 15, Thu 17, Fri 18 (Wed 16 is the Day of Reconciliation).
        _policy.ClientInfoDueAt(TestData.Now).ShouldBe(new DateTimeOffset(2026, 12, 18, 10, 0, 0, SouthAfricanCalendar.Offset));

    [Fact]
    public void The_appeal_deadline_is_30_days_after_the_decline() =>
        _policy.AppealDeadline(TestData.Now).ShouldBe(TestData.Now.AddDays(30));

    [Fact]
    public void Settings_come_from_configuration()
    {
        var policy = new DisputePolicy(new DisputePolicyOptions { DisputeWindowDays = 60, ApprovalThresholdCents = 100_000 });

        policy.ApprovalThreshold.ShouldBe(Money.Zar(100_000));
        Codes(policy.CheckEligibility(TestData.CardPurchase(occurredAt: TestData.Now.AddDays(-61)), TestData.Now))
            .ShouldBe([DisputePolicy.OutsideDisputeWindow]);
    }

    private static string[] Codes(IReadOnlyList<RuleViolation> violations) => [.. violations.Select(v => v.Code)];
}
