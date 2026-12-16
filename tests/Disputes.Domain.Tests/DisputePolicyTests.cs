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
    public void A_card_transaction_can_be_disputed_until_the_end_of_the_120th_day_after_it()
    {
        // 10 December 2026 minus 120 days is 12 August 2026. The window counts South African calendar days, so the
        // client has the whole of the last day, whatever time the purchase was made.
        var purchase = TestData.CardPurchase(occurredAt: new DateTimeOffset(2026, 8, 12, 23, 30, 0, SouthAfricanCalendar.Offset));

        _policy.DisputeDeadline(purchase).ShouldBe(new DateOnly(2026, 12, 10));
        _policy.CheckEligibility(purchase, new DateTimeOffset(2026, 12, 10, 23, 59, 59, SouthAfricanCalendar.Offset)).ShouldBeEmpty();
    }

    [Fact]
    public void A_card_transaction_older_than_120_days_is_not_eligible()
    {
        var violations = _policy.CheckEligibility(TestData.CardPurchase(occurredAt: TestData.Now.AddDays(-121)), TestData.Now);

        Codes(violations).ShouldBe([DisputePolicy.OutsideDisputeWindow]);
        violations[0].Message.ShouldBe("This payment is more than 120 days old, so it can't be disputed online. Please call us on 0860 000 000 and we'll help.");
    }

    [Fact]
    public void A_debit_order_can_be_disputed_for_60_days_counted_from_the_day_after_it()
    {
        // The payment system's rule since 13 April 2026: 60 calendar days, starting the day after the debit and
        // including the 60th day. A debit on 1 March can be disputed until the end of 30 April.
        var debit = TestData.CardPurchase(
            channel: TransactionChannel.DebitOrder,
            occurredAt: new DateTimeOffset(2026, 3, 1, 23, 30, 0, SouthAfricanCalendar.Offset),
            cardLast4: null);

        _policy.DisputeDeadline(debit).ShouldBe(new DateOnly(2026, 4, 30));
        _policy.CheckEligibility(debit, new DateTimeOffset(2026, 4, 30, 23, 59, 0, SouthAfricanCalendar.Offset)).ShouldBeEmpty();

        var violations = _policy.CheckEligibility(debit, new DateTimeOffset(2026, 5, 1, 0, 1, 0, SouthAfricanCalendar.Offset));
        Codes(violations).ShouldBe([DisputePolicy.OutsideDisputeWindow]);
        violations[0].Message.ShouldBe(
            "Debit orders can be disputed online for up to 60 days. For an older debit order, please call us on 0860 000 000, " +
            "or ask the company that collected it for a refund.");
    }

    [Fact]
    public void The_deadline_uses_the_south_african_date_not_the_utc_date()
    {
        // 23:30 on 1 March in South Africa is still 1 March, although it is 21:30 UTC. At 00:30 on 2 March South
        // African time it is still 1 March in UTC; the South African date is the one that counts.
        var debit = TestData.CardPurchase(
            channel: TransactionChannel.DebitOrder,
            occurredAt: new DateTimeOffset(2026, 3, 2, 0, 30, 0, SouthAfricanCalendar.Offset),
            cardLast4: null);

        _policy.DisputeDeadline(debit).ShouldBe(new DateOnly(2026, 5, 1));
    }

    [Fact]
    public void Only_rand_transactions_can_be_disputed_online()
    {
        var dollars = TestData.CardPurchase() with { Amount = new Money(25_000, "USD") };

        var violations = _policy.CheckEligibility(dollars, TestData.Now);

        Codes(violations).ShouldBe([DisputePolicy.CurrencyNotSupported]);
        violations[0].Message.ShouldBe("We can only take disputes online for payments in rand. Please call us on 0860 000 000 and we'll gladly help.");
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
        violations[0].Message.ShouldBe("You've already disputed this transaction (DSP-2026-000123), and we're working on it.");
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
    public void Settings_that_would_break_a_promise_are_refused_at_start_up()
    {
        // Missing a reason's rule, a window of zero days, or an approval limit of nothing would each surface later as
        // a crash or a wrong answer to a client. They fail when the service starts instead.
        var missingReason = new DisputePolicyOptions
        {
            Reasons = TestData.Policy.Options.Reasons.Where(r => r.Key != DisputeReason.CashNotDispensed).ToDictionary(),
        };
        Should.Throw<ArgumentException>(() => new DisputePolicy(missingReason)).Message.ShouldContain("CashNotDispensed");

        Should.Throw<ArgumentException>(() => new DisputePolicy(new DisputePolicyOptions { AppealWindowDays = 0 }))
            .Message.ShouldContain("AppealWindowDays");
        Should.Throw<ArgumentException>(() => new DisputePolicy(new DisputePolicyOptions { ApprovalThresholdCents = 0 }))
            .Message.ShouldContain("ApprovalThresholdCents");
        Should.Throw<ArgumentException>(() => new DisputePolicy(new DisputePolicyOptions
        {
            DisputeWindowDays = new Dictionary<TransactionChannel, int> { [TransactionChannel.Card] = 0 },
        })).Message.ShouldContain("Card");
    }

    [Fact]
    public void A_channel_without_a_window_says_to_call_rather_than_quoting_zero_days()
    {
        var policy = new DisputePolicy(new DisputePolicyOptions
        {
            DisputeWindowDays = new Dictionary<TransactionChannel, int> { [TransactionChannel.Card] = 120 },
        });

        var violation = policy.CheckEligibility(TestData.CardPurchase(channel: TransactionChannel.Eft, cardLast4: null), TestData.Now)
            .Single(v => v.Code == DisputePolicy.OutsideDisputeWindow);

        violation.Message.ShouldNotContain("0 days");
        violation.Message.ShouldContain("call us");
        violation.Message.ShouldContain(policy.Options.ContactPhone);
    }

    [Fact]
    public void The_last_day_to_appeal_is_the_30th_South_African_day_after_the_decline()
    {
        _policy.LastDayToAppeal(TestData.Now).ShouldBe(new DateOnly(2027, 1, 9));

        // 23:30 UTC on 9 December is already 10 December in South Africa, so the count starts from 10 December.
        _policy.LastDayToAppeal(new DateTimeOffset(2026, 12, 9, 23, 30, 0, TimeSpan.Zero)).ShouldBe(new DateOnly(2027, 1, 9));
    }

    [Fact]
    public void A_resolution_date_can_move_at_most_the_configured_number_of_days_past_the_original_one() =>
        _policy.LatestResolutionDate(DisputeReason.DuplicateCharge, TestData.Now).ShouldBe(
            _policy.Calendar.NextBusinessDayIfClosed(
                _policy.ResolutionDueAt(DisputeReason.DuplicateCharge, TestData.Now).AddDays(_policy.Options.MaxResolutionDateMoveDays)));

    [Fact]
    public void Settings_come_from_configuration()
    {
        var policy = new DisputePolicy(new DisputePolicyOptions
        {
            DisputeWindowDays = new Dictionary<TransactionChannel, int> { [TransactionChannel.Card] = 60 },
            ApprovalThresholdCents = 100_000,
        });

        policy.ApprovalThreshold.ShouldBe(Money.Zar(100_000));
        Codes(policy.CheckEligibility(TestData.CardPurchase(occurredAt: TestData.Now.AddDays(-61)), TestData.Now))
            .ShouldBe([DisputePolicy.OutsideDisputeWindow]);
    }

    [Fact]
    public void A_channel_without_a_configured_window_cannot_be_disputed()
    {
        // Fail safe: a new channel added without a window gets no window, not an unlimited one.
        var policy = new DisputePolicy(new DisputePolicyOptions
        {
            DisputeWindowDays = new Dictionary<TransactionChannel, int> { [TransactionChannel.Card] = 120 },
        });

        Codes(policy.CheckEligibility(TestData.CardPurchase(channel: TransactionChannel.Eft, cardLast4: null), TestData.Now))
            .ShouldBe([DisputePolicy.OutsideDisputeWindow]);
    }

    private static string[] Codes(IReadOnlyList<RuleViolation> violations) => [.. violations.Select(v => v.Code)];
}
