using static DisputePortal.Disputes.Domain.Tests.TestData;

namespace DisputePortal.Disputes.Domain.Tests;

/// <summary>The dispute's behaviour through its whole life, including the rules that protect clients and the bank.</summary>
public sealed class DisputeTests
{
    private static readonly DateTimeOffset Later = Now.AddHours(3);

    [Fact]
    public void Submitting_creates_a_submitted_dispute_with_a_resolution_date_and_a_first_event()
    {
        var dispute = SubmittedDispute();

        dispute.Status.ShouldBe(DisputeStatus.Submitted);
        dispute.Version.ShouldBe(0);
        dispute.DisputedAmount.ShouldBe(Money.Zar(25_000));
        dispute.Transaction.MerchantName.ShouldBe("Ubuntu Coffee Co");
        dispute.SlaDueAt.ShouldBe(Policy.ResolutionDueAt(DisputeReason.DuplicateCharge, Now));
        dispute.CreatedAt.ShouldBe(Now);

        var submitted = dispute.Events.ShouldHaveSingleItem();
        submitted.Type.ShouldBe(DisputeEventTypes.Submitted);
        submitted.ActorType.ShouldBe(ActorType.Client);
        submitted.ActorId.ShouldBe(CustomerId.ToString());
        submitted.DisputeId.ShouldBe(dispute.Id);
        submitted.Data["amountMinor"].ShouldBe("25000");
    }

    [Fact]
    public void An_ineligible_transaction_cannot_be_disputed()
    {
        var exception = Should.Throw<DisputeRuleViolationException>(() => Dispute.Submit(
            Guid.CreateVersion7(), "DSP-2026-000124", CustomerId, CardPurchase(status: TransactionStatus.Pending),
            DisputeReason.DuplicateCharge, "Charged twice.", Money.Zar(25_000), Policy, Now));

        exception.Violations.Select(v => v.Code).ShouldBe([DisputePolicy.TransactionPending]);
    }

    [Fact]
    public void The_reason_must_apply_to_the_transaction_channel()
    {
        var exception = Should.Throw<DisputeRuleViolationException>(() => Dispute.Submit(
            Guid.CreateVersion7(), "DSP-2026-000124", CustomerId, CardPurchase(), DisputeReason.CashNotDispensed,
            "No cash came out.", Money.Zar(25_000), Policy, Now));

        exception.Violations.Select(v => v.Code).ShouldBe([DisputePolicy.ReasonNotAllowed]);
    }

    [Theory]
    [InlineData("4417123412341234")]
    [InlineData("44a7")]
    public void Only_the_last_four_card_digits_may_be_stored(string cardDigits) =>
        Should.Throw<ArgumentException>(() => Dispute.Submit(
            Guid.CreateVersion7(), "DSP-2026-000124", CustomerId, CardPurchase(cardLast4: cardDigits),
            DisputeReason.DuplicateCharge, "Charged twice.", Money.Zar(25_000), Policy, Now));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_description_is_required(string description) =>
        Should.Throw<DisputeRuleViolationException>(() => Dispute.Submit(
            Guid.CreateVersion7(), "DSP-2026-000124", CustomerId, CardPurchase(), DisputeReason.DuplicateCharge,
            description, Money.Zar(25_000), Policy, Now)).Violations[0].Code.ShouldBe("TextRequired");

    [Fact]
    public void Descriptions_are_trimmed_and_limited_to_2000_characters()
    {
        var tooLong = new string('x', Dispute.MaxDescriptionLength + 1);
        Should.Throw<DisputeRuleViolationException>(() => Dispute.Submit(
            Guid.CreateVersion7(), "DSP-2026-000124", CustomerId, CardPurchase(), DisputeReason.DuplicateCharge,
            tooLong, Money.Zar(25_000), Policy, Now)).Violations[0].ShouldBe(new RuleViolation(
                "TextTooLong", "Please keep your description to 2000 characters or fewer."));

        Dispute.Submit(Guid.CreateVersion7(), "DSP-2026-000124", CustomerId, CardPurchase(), DisputeReason.DuplicateCharge,
            "  Charged twice.  ", Money.Zar(25_000), Policy, Now).Description.ShouldBe("Charged twice.");
    }

    [Theory]
    [InlineData("Charged twice.\0")]
    [InlineData("Charged \u0007twice.")]
    [InlineData("Charged \u202Eecivwt.")]
    [InlineData("Charged \u2066twice.\u2069")]
    [InlineData("Charged\u200B twice.")]
    [InlineData("Charged \u200Ftwice.")]
    [InlineData("Charged \uFEFFtwice.")]
    [InlineData("Charged \u061Ctwice.")]
    public void Text_with_hidden_control_characters_is_rejected(string description) =>
        // NUL cannot be stored in PostgreSQL's jsonb, and bidirectional overrides can make text read differently to
        // an agent than it was written. Rejecting them keeps the record honest and the save from failing later.
        Should.Throw<DisputeRuleViolationException>(() => Dispute.Submit(
            Guid.CreateVersion7(), "DSP-2026-000124", CustomerId, CardPurchase(), DisputeReason.DuplicateCharge,
            description, Money.Zar(25_000), Policy, Now)).Violations[0].Code.ShouldBe("TextHasControlCharacters");

    [Theory]
    [InlineData("They charged me twice 🤦‍♂️")]
    [InlineData("Family trip cancelled 👨‍👩‍👧")]
    [InlineData("می‌خواهم refund")]
    public void Emoji_and_scripts_that_join_characters_are_accepted(string description) =>
        // Emoji pasted from a phone keyboard join their parts with U+200D, and some scripts need U+200C. Refusing them
        // would tell a client to remove "hidden characters" they can't see or find.
        Dispute.Submit(Guid.CreateVersion7(), "DSP-2026-000124", CustomerId, CardPurchase(), DisputeReason.DuplicateCharge,
            description, Money.Zar(25_000), Policy, Now).Description.ShouldBe(description);

    [Fact]
    public void Half_of_a_surrogate_pair_is_rejected()
    {
        // Built here rather than as test data: the test runner passes data as UTF-8, which would replace a lone
        // surrogate with U+FFFD before the check ever saw it.
        foreach (var description in new[] { "Charged " + '\uD83D' + " twice.", "Charged twice. " + '\uDE00' })
        {
            Should.Throw<DisputeRuleViolationException>(() => Dispute.Submit(
                Guid.CreateVersion7(), "DSP-2026-000124", CustomerId, CardPurchase(), DisputeReason.DuplicateCharge,
                description, Money.Zar(25_000), Policy, Now)).Violations[0].Code.ShouldBe("TextHasControlCharacters");
        }
    }

    [Fact]
    public void Emoji_and_accented_names_are_allowed_in_text() =>
        // A properly paired surrogate (an emoji) and letters from South African languages are ordinary text.
        Dispute.Submit(Guid.CreateVersion7(), "DSP-2026-000124", CustomerId, CardPurchase(), DisputeReason.DuplicateCharge,
            "Charged twice at Caf\u00E9 Ng\u00FCni \uD83D\uDE21", Money.Zar(25_000), Policy, Now)
            .Description.ShouldBe("Charged twice at Caf\u00E9 Ng\u00FCni \uD83D\uDE21");

    [Fact]
    public void Line_breaks_and_tabs_are_allowed_in_text() =>
        Dispute.Submit(Guid.CreateVersion7(), "DSP-2026-000124", CustomerId, CardPurchase(), DisputeReason.DuplicateCharge,
            "Charged twice:\r\n\t08:14 and 08:15.", Money.Zar(25_000), Policy, Now)
            .Description.ShouldBe("Charged twice:\r\n\t08:14 and 08:15.");

    [Fact]
    public void Every_change_increments_the_version_and_records_the_status_change()
    {
        var dispute = SubmittedDispute();
        dispute.Claim(AgentLerato, Later);

        dispute.Version.ShouldBe(1);
        dispute.UpdatedAt.ShouldBe(Later);
        var claimed = dispute.Events[^1];
        claimed.Type.ShouldBe(DisputeEventTypes.CaseClaimed);
        claimed.Data["from"].ShouldBe(nameof(DisputeStatus.Submitted));
        claimed.Data["to"].ShouldBe(nameof(DisputeStatus.InReview));
        claimed.OccurredAt.ShouldBe(Later);
    }

    [Fact]
    public void A_small_credit_is_upheld_by_the_agent_and_closed_by_the_saga()
    {
        var dispute = InReview(cents: 25_000);

        dispute.Uphold(AgentLerato, Policy, Later);
        dispute.Status.ShouldBe(DisputeStatus.Upheld);

        dispute.CompleteResolution(DisputeOutcome.Refunded, Later.AddMinutes(5));
        dispute.Status.ShouldBe(DisputeStatus.Closed);
        dispute.Outcome.ShouldBe(DisputeOutcome.Refunded);
        dispute.ClosedAt.ShouldBe(Later.AddMinutes(5));
    }

    [Fact]
    public void A_credit_above_the_threshold_needs_a_supervisor()
    {
        var dispute = InReview(cents: 500_001);

        dispute.Uphold(AgentLerato, Policy, Later);

        dispute.Status.ShouldBe(DisputeStatus.PendingApproval);
        dispute.Events[^1].Type.ShouldBe(DisputeEventTypes.CreditApprovalRequested);
    }

    [Fact]
    public void A_credit_exactly_at_the_threshold_does_not_need_a_supervisor()
    {
        var dispute = InReview(cents: 500_000);

        dispute.Uphold(AgentLerato, Policy, Later);

        dispute.Status.ShouldBe(DisputeStatus.Upheld);
    }

    [Fact]
    public void A_supervisor_approves_a_large_credit()
    {
        var dispute = InReview(cents: 750_000);
        dispute.Uphold(AgentLerato, Policy, Later);

        dispute.ApproveCredit(SupervisorJohan, Later.AddHours(1));

        dispute.Status.ShouldBe(DisputeStatus.Upheld);
        dispute.Events[^1].ActorType.ShouldBe(ActorType.Supervisor);
    }

    [Fact]
    public void The_agent_who_requested_a_credit_cannot_approve_it()
    {
        var dispute = InReview(cents: 750_000);
        dispute.Uphold(AgentLerato, Policy, Later);

        Should.Throw<DisputeRuleViolationException>(() => dispute.ApproveCredit(AgentLerato, Later))
            .Violations[0].Code.ShouldBe("FourEyesRequired");
        Should.Throw<DisputeRuleViolationException>(() => dispute.RejectCredit(AgentLerato, Explanation, Policy, Later))
            .Violations[0].Code.ShouldBe("FourEyesRequired");
    }

    [Theory]
    [InlineData(DisputeStatus.Submitted)]
    [InlineData(DisputeStatus.InReview)]
    [InlineData(DisputeStatus.AwaitingClientInfo)]
    public void A_credit_cannot_be_approved_or_rejected_before_an_agent_asks_for_it(DisputeStatus status)
    {
        // Without this, a supervisor alone could uphold any dispute: the second pair of eyes would be missing.
        var dispute = InStatus(status);

        Should.Throw<InvalidDisputeTransitionException>(() => dispute.ApproveCredit(SupervisorJohan, Later));
        Should.Throw<InvalidDisputeTransitionException>(() => dispute.RejectCredit(SupervisorJohan, Explanation, Policy, Later));

        dispute.Status.ShouldBe(status);
    }

    [Fact]
    public void The_dispute_records_who_asked_for_a_credit_and_who_decided()
    {
        var dispute = InStatus(DisputeStatus.PendingApproval);
        dispute.ApprovalRequestedBy.ShouldBe(AgentLerato);
        dispute.ApprovalDecidedBy.ShouldBeNull();

        dispute.ApproveCredit(SupervisorJohan, Later);

        dispute.ApprovalRequestedBy.ShouldBe(AgentLerato);
        dispute.ApprovalDecidedBy.ShouldBe(SupervisorJohan);
    }

    [Fact]
    public void A_supervisor_rejecting_a_credit_declines_the_dispute()
    {
        var dispute = InReview(cents: 750_000);
        dispute.Uphold(AgentLerato, Policy, Later);

        dispute.RejectCredit(SupervisorJohan, Explanation, Policy, Later);

        dispute.Status.ShouldBe(DisputeStatus.Declined);
        dispute.DeclinedByAgentId.ShouldBe(AgentLerato);
        dispute.DeclinedAt.ShouldBe(Later);
    }

    [Fact]
    public void Only_the_assigned_agent_can_work_the_case()
    {
        var dispute = InReview();

        Should.Throw<DisputeRuleViolationException>(() => dispute.Uphold(AgentSipho, Policy, Later))
            .Violations[0].Code.ShouldBe("NotAssignedAgent");
        Should.Throw<DisputeRuleViolationException>(() => dispute.Decline(AgentSipho, Explanation, Policy, Later));
        Should.Throw<DisputeRuleViolationException>(() => dispute.RequestInformation(AgentSipho, "Receipt?", Policy, Later));
    }

    [Fact]
    public void A_request_for_information_waits_for_the_client_and_returns_to_review()
    {
        var dispute = InReview();

        dispute.RequestInformation(AgentLerato, "Please upload your receipt.", Policy, Later);
        dispute.Status.ShouldBe(DisputeStatus.AwaitingClientInfo);
        dispute.ClientInfoDueAt.ShouldBe(Policy.ClientInfoDueAt(Later));

        dispute.ProvideInformation("Receipt uploaded.", Later.AddDays(1));
        dispute.Status.ShouldBe(DisputeStatus.InReview);
        dispute.ClientInfoDueAt.ShouldBeNull();
        dispute.Events[^1].ActorType.ShouldBe(ActorType.Client);
    }

    [Fact]
    public void An_unanswered_request_declines_the_dispute_only_after_the_deadline()
    {
        var dispute = InReview();
        dispute.RequestInformation(AgentLerato, "Please upload your receipt.", Policy, Later);
        var dueAt = dispute.ClientInfoDueAt!.Value;

        Should.Throw<DisputeRuleViolationException>(() => dispute.ExpireInformationRequest(Policy, dueAt));

        dispute.ExpireInformationRequest(Policy, dueAt.AddSeconds(1));
        dispute.Status.ShouldBe(DisputeStatus.Declined);
        dispute.DeclinedByAgentId.ShouldBe(AgentLerato);
        dispute.Events[^1].ActorType.ShouldBe(ActorType.System);
    }

    [Fact]
    public void A_dispute_without_an_outstanding_request_cannot_expire() =>
        Should.Throw<InvalidDisputeTransitionException>(() => InReview().ExpireInformationRequest(Policy, Later.AddDays(30)));

    [Fact]
    public void Another_agent_cannot_take_over_a_case_that_is_waiting_for_the_client()
    {
        var dispute = InStatus(DisputeStatus.AwaitingClientInfo);

        Should.Throw<InvalidDisputeTransitionException>(() => dispute.Claim(AgentSipho, Later));

        dispute.AssignedAgentId.ShouldBe(AgentLerato);
        dispute.ClientInfoDueAt.ShouldNotBeNull();
    }

    [Theory]
    [InlineData(DisputeStatus.Submitted)]
    [InlineData(DisputeStatus.Appealed)]
    public void A_client_answer_only_counts_while_a_question_is_outstanding(DisputeStatus status)
    {
        // Otherwise the case would move to "in review" with nobody assigned, leaving the queue with no one to work it.
        var dispute = InStatus(status);

        Should.Throw<InvalidDisputeTransitionException>(() => dispute.ProvideInformation("Here is my receipt.", Later));

        dispute.Status.ShouldBe(status);
    }

    [Fact]
    public void Withdrawing_clears_an_outstanding_question()
    {
        var dispute = InStatus(DisputeStatus.AwaitingClientInfo);

        dispute.Withdraw(Later);

        dispute.ClientInfoDueAt.ShouldBeNull();
    }

    [Fact]
    public void The_client_can_withdraw_before_a_decision()
    {
        var submitted = SubmittedDispute();
        submitted.Withdraw(Later);
        submitted.Status.ShouldBe(DisputeStatus.Withdrawn);
        submitted.Outcome.ShouldBe(DisputeOutcome.Withdrawn);
        submitted.ClosedAt.ShouldBe(Later);

        var awaiting = InReview();
        awaiting.RequestInformation(AgentLerato, "Receipt?", Policy, Later);
        awaiting.Withdraw(Later);
        awaiting.Status.ShouldBe(DisputeStatus.Withdrawn);
        awaiting.ClientInfoDueAt.ShouldBeNull();
    }

    [Fact]
    public void The_client_cannot_withdraw_while_an_agent_is_reviewing() =>
        Should.Throw<InvalidDisputeTransitionException>(() => InReview().Withdraw(Later));

    [Fact]
    public void A_declined_dispute_can_be_appealed_until_the_end_of_the_30th_day_and_gets_a_new_resolution_date()
    {
        // Declined on 10 December 2026, so the last day to appeal is 9 January 2027, until midnight South African time.
        var dispute = Declined();
        var lastMoment = new DateTimeOffset(2027, 1, 9, 23, 59, 59, SouthAfricanCalendar.Offset);

        dispute.Appeal("The merchant confirmed it was one order.", Policy, lastMoment);

        dispute.Status.ShouldBe(DisputeStatus.Appealed);
        dispute.AssignedAgentId.ShouldBeNull();
        dispute.SlaDueAt.ShouldBe(Policy.ResolutionDueAt(dispute.Reason, lastMoment));
    }

    [Fact]
    public void An_appeal_after_the_30th_day_is_rejected()
    {
        var dispute = Declined();
        var tooLate = new DateTimeOffset(2027, 1, 10, 0, 0, 0, SouthAfricanCalendar.Offset);

        Should.Throw<DisputeRuleViolationException>(() => dispute.Appeal("Late appeal.", Policy, tooLate))
            .Violations[0].Code.ShouldBe("AppealWindowClosed");
    }

    [Fact]
    public void An_appeal_must_be_reviewed_by_a_different_agent()
    {
        var dispute = Declined();
        dispute.Appeal("The merchant confirmed it was one order.", Policy, Later);

        Should.Throw<DisputeRuleViolationException>(() => dispute.Claim(AgentLerato, Later))
            .Violations[0].Code.ShouldBe("AppealNeedsDifferentAgent");

        dispute.Claim(AgentSipho, Later);
        dispute.Status.ShouldBe(DisputeStatus.InReview);
        dispute.AssignedAgentId.ShouldBe(AgentSipho);
    }

    [Fact]
    public void The_supervisor_who_rejected_a_credit_cannot_review_the_appeal()
    {
        var dispute = InStatus(DisputeStatus.PendingApproval);
        dispute.RejectCredit(SupervisorJohan, Explanation, Policy, Later);
        dispute.Appeal("The merchant confirmed it was one order.", Policy, Later.AddHours(1));

        Should.Throw<DisputeRuleViolationException>(() => dispute.Claim(SupervisorJohan, Later.AddHours(2)))
            .Violations[0].Code.ShouldBe("AppealNeedsDifferentAgent");
        Should.Throw<DisputeRuleViolationException>(() => dispute.Claim(AgentLerato, Later.AddHours(2)));
    }

    [Fact]
    public void A_dispute_can_be_appealed_once_and_then_the_client_is_pointed_to_the_ombud()
    {
        var dispute = Declined();
        dispute.Appeal("The merchant confirmed it was one order.", Policy, Later);
        dispute.AppealedAt.ShouldBe(Later);
        dispute.Claim(AgentSipho, Later.AddHours(1));
        dispute.Decline(AgentSipho, Explanation, Policy, Later.AddHours(2));

        var violation = Should.Throw<DisputeRuleViolationException>(() =>
            dispute.Appeal("Please look again.", Policy, Later.AddHours(3))).Violations[0];

        violation.Code.ShouldBe("NoAppealsLeft");
        violation.Message.ShouldContain("National Financial Ombud");
        dispute.Status.ShouldBe(DisputeStatus.Declined);
    }

    [Fact]
    public void A_declined_appeal_closes_without_waiting_because_no_further_appeal_is_possible()
    {
        var dispute = Declined();
        dispute.Appeal("The merchant confirmed it was one order.", Policy, Later);
        dispute.Claim(AgentSipho, Later.AddHours(1));
        dispute.Decline(AgentSipho, Explanation, Policy, Later.AddHours(2));

        dispute.CloseAfterAppealWindow(Policy, Later.AddHours(3));

        dispute.Status.ShouldBe(DisputeStatus.Closed);
        dispute.Outcome.ShouldBe(DisputeOutcome.Declined);
    }

    [Fact]
    public void A_declined_dispute_closes_once_the_appeal_window_has_passed()
    {
        var dispute = Declined();
        var lastMoment = new DateTimeOffset(2027, 1, 9, 23, 59, 59, SouthAfricanCalendar.Offset);

        Should.Throw<DisputeRuleViolationException>(() => dispute.CloseAfterAppealWindow(Policy, lastMoment))
            .Violations[0].Code.ShouldBe("AppealWindowOpen");

        dispute.CloseAfterAppealWindow(Policy, lastMoment.AddSeconds(1));
        dispute.Status.ShouldBe(DisputeStatus.Closed);
        dispute.Outcome.ShouldBe(DisputeOutcome.Declined);
    }

    [Fact]
    public void Only_a_declined_dispute_closes_after_the_appeal_window() =>
        Should.Throw<InvalidDisputeTransitionException>(() => InReview().CloseAfterAppealWindow(Policy, Later));

    [Fact]
    public void Resolution_can_only_complete_an_upheld_dispute_with_a_money_outcome()
    {
        Should.Throw<InvalidDisputeTransitionException>(() => InReview().CompleteResolution(DisputeOutcome.Refunded, Later));

        var upheld = InReview();
        upheld.Uphold(AgentLerato, Policy, Later);
        Should.Throw<ArgumentOutOfRangeException>(() => upheld.CompleteResolution(DisputeOutcome.Declined, Later));
    }

    [Fact]
    public void An_ended_dispute_cannot_change()
    {
        var dispute = SubmittedDispute();
        dispute.Withdraw(Later);

        Should.Throw<InvalidDisputeTransitionException>(() => dispute.Claim(AgentLerato, Later));
        Should.Throw<InvalidDisputeTransitionException>(() => dispute.Withdraw(Later));
        Should.Throw<InvalidDisputeTransitionException>(() => dispute.Appeal("Again.", Policy, Later));
        dispute.Events.Count.ShouldBe(2);
    }

    [Fact]
    public void A_rejected_action_leaves_the_dispute_unchanged()
    {
        var dispute = InReview();
        var version = dispute.Version;
        var events = dispute.Events.Count;

        Should.Throw<InvalidDisputeTransitionException>(() => dispute.Withdraw(Later));

        dispute.Status.ShouldBe(DisputeStatus.InReview);
        dispute.Version.ShouldBe(version);
        dispute.Events.Count.ShouldBe(events);
    }

    [Fact]
    public void The_timeline_records_every_step_in_order()
    {
        var dispute = InReview(cents: 750_000);
        dispute.Uphold(AgentLerato, Policy, Later);
        dispute.ApproveCredit(SupervisorJohan, Later);
        dispute.CompleteResolution(DisputeOutcome.Refunded, Later);

        dispute.Events.Select(e => e.Type).ShouldBe(
        [
            DisputeEventTypes.Submitted, DisputeEventTypes.CaseClaimed, DisputeEventTypes.CreditApprovalRequested,
            DisputeEventTypes.CreditApproved, DisputeEventTypes.Closed,
        ]);
        dispute.Events.Select(e => e.Id).ShouldBeUnique();
    }

    [Fact]
    public void Actors_identify_who_did_what()
    {
        Actor.Client(CustomerId).ShouldBe(new Actor(ActorType.Client, CustomerId.ToString()));
        Actor.Agent(AgentLerato).Type.ShouldBe(ActorType.Agent);
        Actor.Supervisor(SupervisorJohan).Type.ShouldBe(ActorType.Supervisor);
        Actor.System("sla-sweeper").Id.ShouldBe("sla-sweeper");
    }

    [Fact]
    public void The_key_a_client_lodged_with_is_kept_with_the_request_fingerprint()
    {
        var dispute = Dispute.Submit(
            Guid.CreateVersion7(Now), "DSP-2026-000123", CustomerId, CardPurchase(), DisputeReason.DuplicateCharge,
            "I was charged twice for the same coffee.", Money.Zar(25_000), Policy, Now,
            submissionKey: new SubmissionKey("0193f1a2-5a1e-7000-8000-000000000001", Fingerprint));

        dispute.IdempotencyKey.ShouldBe("0193f1a2-5a1e-7000-8000-000000000001");
        dispute.RequestFingerprint.ShouldBe(Fingerprint);
    }

    [Fact]
    public void Without_a_key_there_is_nothing_to_match_a_retry_against()
    {
        var dispute = SubmittedDispute();

        dispute.IdempotencyKey.ShouldBeNull();
        dispute.RequestFingerprint.ShouldBeNull();
    }

    [Theory]
    [InlineData("short", Fingerprint)]
    [InlineData("has spaces in the key value", Fingerprint)]
    [InlineData("a-key-that-is-far-too-long-to-be-anything-but-a-mistake-or-an-attack-0123456789", Fingerprint)]
    [InlineData("0193f1a2-5a1e-7000-8000-000000000001", "not-a-sha-256")]
    [InlineData("0193f1a2-5a1e-7000-8000-000000000001", "9F86D081884C7D659A2FEAA0C55AD015A3BF4F1B2B0B822CD15D6C15B0F00A08")]
    public void A_malformed_key_or_fingerprint_is_refused(string key, string fingerprint) =>
        Should.Throw<ArgumentException>(() => new SubmissionKey(key, fingerprint));

    private const string Fingerprint = "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08";
}
