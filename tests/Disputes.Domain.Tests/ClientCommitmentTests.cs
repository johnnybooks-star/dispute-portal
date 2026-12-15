using static DisputePortal.Disputes.Domain.Tests.TestData;

namespace DisputePortal.Disputes.Domain.Tests;

/// <summary>
/// The promises the portal makes to clients about what they complain about most: a date they can rely on, no case
/// closed in silence, one case whichever way they contact us, money worries handled first, and scams handled as scams.
/// See docs/customer-research.md for the evidence behind each one.
/// </summary>
public sealed class ClientCommitmentTests
{
    private static readonly DateTimeOffset Later = Now.AddDays(2);

    // A committed date that can be relied on.

    [Fact]
    public void The_assigned_agent_can_move_the_resolution_date_with_a_reason_the_client_sees()
    {
        var dispute = InReview();
        var promised = dispute.SlaDueAt;
        var newDate = promised.AddDays(7);

        dispute.ChangeResolutionDate(AgentLerato, newDate, "The merchant has 10 more days to send its records.", Policy, Later);

        dispute.SlaDueAt.ShouldBe(Policy.Calendar.NextBusinessDayIfClosed(newDate));
        var change = dispute.Events[^1];
        change.Type.ShouldBe(DisputeEventTypes.ResolutionDateChanged);
        change.Data["previousDueAt"].ShouldBe(promised.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture));
        change.Data["changeReason"].ShouldBe("The merchant has 10 more days to send its records.");
        dispute.Status.ShouldBe(DisputeStatus.InReview);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_resolution_date_cannot_change_without_a_reason(string reason) =>
        Should.Throw<DisputeRuleViolationException>(() =>
            InReview().ChangeResolutionDate(AgentLerato, Now.AddDays(40), reason, Policy, Later));

    [Fact]
    public void Only_the_assigned_agent_can_move_the_resolution_date() =>
        Should.Throw<DisputeRuleViolationException>(() =>
            InReview().ChangeResolutionDate(AgentSipho, Now.AddDays(40), "Waiting for the merchant.", Policy, Later))
            .Violations.ShouldContain(v => v.Code == "NotAssignedAgent");

    [Fact]
    public void A_resolution_date_cannot_move_into_the_past() =>
        // A Thursday, so the date is not moved forward to the next business day.
        Should.Throw<DisputeRuleViolationException>(() =>
            InReview().ChangeResolutionDate(AgentLerato, Now.AddHours(2), "Resolved sooner.", Policy, Now.AddHours(3)))
            .Violations.ShouldContain(v => v.Code == "ResolutionDateInPast");

    [Fact]
    public void A_resolution_date_cannot_move_further_than_the_rules_allow()
    {
        var dispute = InReview();
        var latest = Policy.LatestResolutionDate(dispute.Reason, dispute.CreatedAt);

        Should.Throw<DisputeRuleViolationException>(() =>
                dispute.ChangeResolutionDate(AgentLerato, latest.AddDays(1), "Waiting for the merchant.", Policy, Later))
            .Violations.ShouldContain(v => v.Code == "ResolutionDateTooLate");

        dispute.ChangeResolutionDate(AgentLerato, latest, "Waiting for the merchant.", Policy, Later);
        dispute.SlaDueAt.ShouldBe(latest);
    }

    [Fact]
    public void An_earlier_date_is_allowed_because_it_is_good_news()
    {
        var dispute = InReview();
        dispute.ChangeResolutionDate(AgentLerato, Now.AddDays(5), "The merchant has already confirmed the refund.", Policy, Later);
        dispute.SlaDueAt.ShouldBeLessThan(Now.AddDays(30));
    }

    [Fact]
    public void Moving_the_date_to_the_same_day_is_not_a_change() =>
        Should.Throw<DisputeRuleViolationException>(() =>
        {
            var dispute = InReview();
            dispute.ChangeResolutionDate(AgentLerato, dispute.SlaDueAt, "No change.", Policy, Later);
        }).Violations.ShouldContain(v => v.Code == "ResolutionDateUnchanged");

    // Nothing closes in silence.

    [Fact]
    public void A_decline_tells_the_client_why_what_was_considered_and_how_to_appeal()
    {
        var dispute = InReview();
        dispute.Decline(AgentLerato, Explanation, Policy, Now.AddHours(2));

        var declined = dispute.Events[^1];
        declined.Data["explanation"].ShouldBe(Explanation.Reasons);
        declined.Data["considered"].ShouldBe(Explanation.Considered);
        declined.Data["nextSteps"].ShouldStartWith("We're sorry this isn't the outcome you hoped for.");
        declined.Data["nextSteps"].ShouldContain("appeal by 9 January 2027");
        declined.Data["nextSteps"].ShouldNotContain(Policy.Options.Ombud.Website);
    }

    [Theory]
    [InlineData("", "The merchant's order history.")]
    [InlineData("The merchant shows two separate orders.", "")]
    public void A_decline_needs_both_the_reasons_and_what_was_considered(string reasons, string considered) =>
        Should.Throw<DisputeRuleViolationException>(() =>
            InReview().Decline(AgentLerato, new DeclineExplanation(reasons, considered), Policy, Later));

    [Fact]
    public void A_decline_after_an_appeal_is_final_and_gives_the_ombud_details()
    {
        var dispute = InStatus(DisputeStatus.Appealed);
        dispute.Claim(AgentSipho, Later);
        dispute.Decline(AgentSipho, Explanation, Policy, Later.AddHours(1));

        var nextSteps = dispute.Events[^1].Data["nextSteps"];
        nextSteps.ShouldStartWith("We're sorry we couldn't help more with this.");
        nextSteps.ShouldContain("final decision");
        nextSteps.ShouldContain(Policy.Options.Ombud.Name);
        nextSteps.ShouldContain(Policy.Options.Ombud.Website);
        nextSteps.ShouldContain(Policy.Options.Ombud.Phone);
    }

    [Fact]
    public void A_rejected_credit_explains_itself_like_any_other_decline()
    {
        var dispute = InStatus(DisputeStatus.PendingApproval);
        dispute.RejectCredit(SupervisorJohan, Explanation, Policy, Later);

        dispute.Events[^1].Data.Keys.ShouldBeSubsetOf(["explanation", "considered", "nextSteps", "from", "to"]);
        dispute.Events[^1].Data["nextSteps"].ShouldContain("appeal by");
    }

    [Fact]
    public void An_unanswered_question_is_declined_with_an_explanation_written_by_the_system()
    {
        var dispute = InStatus(DisputeStatus.AwaitingClientInfo);
        dispute.ExpireInformationRequest(Policy, Now.AddDays(30));

        var expired = dispute.Events[^1];
        expired.Data["explanation"].ShouldContain("hadn't heard back");
        expired.Data["considered"].ShouldNotBeNullOrWhiteSpace();
        expired.Data["nextSteps"].ShouldContain("appeal by");
    }

    public static TheoryData<string> Every_way_a_dispute_ends() =>
        ["Refunded", "Withdrawn before review", "Withdrawn while answering", "Declined and not appealed", "Declined after appeal",
         "Credit rejected", "Question unanswered"];

    [Theory]
    [MemberData(nameof(Every_way_a_dispute_ends))]
    public void Every_decision_and_closure_tells_the_client_what_happens_next(string path)
    {
        var dispute = EndBy(path);

        // Every event that gives the client a decision or ends the case carries the next steps, from one source of wording.
        var decisions = dispute.Events.Where(e =>
            e.Data.TryGetValue("to", out var to) && to is nameof(DisputeStatus.Declined) or nameof(DisputeStatus.Withdrawn) or nameof(DisputeStatus.Closed));

        decisions.ShouldNotBeEmpty();
        decisions.ShouldAllBe(e => !string.IsNullOrWhiteSpace(e.Data["nextSteps"]));
    }

    [Fact]
    public void A_dispute_under_appeal_cannot_be_withdrawn_to_start_again()
    {
        // Declined, appealed, and the reviewer asks a question: withdrawing now and lodging again would buy a second
        // first decision and another appeal, so it is refused. The appeal ends in a final decision.
        var dispute = InStatus(DisputeStatus.Appealed);
        dispute.Claim(AgentSipho, Later);
        dispute.RequestInformation(AgentSipho, "Do you have the delivery note?", Policy, Later.AddHours(1));

        Should.Throw<DisputeRuleViolationException>(() => dispute.Withdraw(Later.AddHours(2)))
            .Violations.ShouldContain(v => v.Code == "DecisionAlreadyMade");
        dispute.Status.ShouldBe(DisputeStatus.AwaitingClientInfo);
    }

    [Fact]
    public void A_closed_decline_is_final_and_gives_the_ombud_details()
    {
        var dispute = Declined();
        dispute.CloseAfterAppealWindow(Policy, Now.AddDays(60));
        dispute.Events[^1].Data["nextSteps"].ShouldContain(Policy.Options.Ombud.Website);
    }

    [Fact]
    public void Closing_after_a_final_decision_does_not_repeat_the_decision_s_apology()
    {
        // The closure follows the decline on the same timeline. Repeating the apology word for word reads as copied
        // text, so the closure says the case is closed and keeps the ombud's details.
        var dispute = InStatus(DisputeStatus.Appealed);
        dispute.Claim(AgentSipho, Later);
        dispute.Decline(AgentSipho, Explanation, Policy, Later.AddHours(1));
        dispute.CloseAfterAppealWindow(Policy, Later.AddHours(2));

        var decision = dispute.Events[^2].Data["nextSteps"];
        var closure = dispute.Events[^1].Data["nextSteps"];
        closure.ShouldNotBe(decision);
        closure.ShouldNotContain("sorry", Case.Insensitive);
        closure.ShouldContain(Policy.Options.Ombud.Name);
        closure.ShouldContain(Policy.Options.Ombud.Phone);
    }

    // One case across every channel.

    [Fact]
    public void Every_event_records_the_channel_it_came_through()
    {
        var dispute = InStatus(DisputeStatus.Closed);

        dispute.Events.Select(e => (e.Type, e.Channel)).ShouldBe(
        [
            (DisputeEventTypes.Submitted, ContactChannel.Online),
            (DisputeEventTypes.CaseClaimed, ContactChannel.Workbench),
            (DisputeEventTypes.CreditApprovalRequested, ContactChannel.Workbench),
            (DisputeEventTypes.CreditApproved, ContactChannel.Workbench),
            (DisputeEventTypes.Closed, ContactChannel.Automated),
        ]);
    }

    [Fact]
    public void A_consultant_can_lodge_a_dispute_for_a_client_who_is_locked_out()
    {
        var dispute = Dispute.Submit(
            Guid.CreateVersion7(Now), "DSP-2026-000124", CustomerId, CardPurchase(), DisputeReason.DuplicateCharge,
            "Client called: charged twice for one coffee.", Money.Zar(25_000), Policy, Now,
            ClientContact.ThroughConsultant(ContactChannel.CallCentre, ConsultantThandi));

        var submitted = dispute.Events.ShouldHaveSingleItem();
        submitted.Channel.ShouldBe(ContactChannel.CallCentre);
        submitted.ActorType.ShouldBe(ActorType.Agent);
        submitted.ActorId.ShouldBe(ConsultantThandi.ToString());
        dispute.CustomerId.ShouldBe(CustomerId);
    }

    [Fact]
    public void A_client_can_answer_withdraw_or_appeal_through_a_consultant()
    {
        var branch = ClientContact.ThroughConsultant(ContactChannel.Branch, ConsultantThandi);

        var answered = InStatus(DisputeStatus.AwaitingClientInfo);
        answered.ProvideInformation("Till slip shown at the branch.", Later, branch);
        answered.Events[^1].Channel.ShouldBe(ContactChannel.Branch);

        var withdrawn = SubmittedDispute();
        withdrawn.Withdraw(Later, branch);
        withdrawn.Events[^1].Channel.ShouldBe(ContactChannel.Branch);

        var appealed = Declined();
        appealed.Appeal("The merchant confirmed it was one order.", Policy, Later, branch);
        appealed.Events[^1].Channel.ShouldBe(ContactChannel.Branch);
    }

    [Theory]
    [InlineData(ContactChannel.Online)]
    [InlineData(ContactChannel.Workbench)]
    [InlineData(ContactChannel.Automated)]
    public void Only_a_staffed_channel_can_capture_a_request_for_a_client(ContactChannel channel) =>
        Should.Throw<ArgumentOutOfRangeException>(() => ClientContact.ThroughConsultant(channel, ConsultantThandi));

    [Fact]
    public void A_consultant_must_be_identified() =>
        Should.Throw<ArgumentException>(() => ClientContact.ThroughConsultant(ContactChannel.Chat, Guid.Empty));

    [Fact]
    public void Every_event_is_numbered_in_the_order_it_happened_even_within_the_same_instant()
    {
        // Lodging with the urgent flag records two events at the same moment; the numbers keep them in order.
        var dispute = SubmittedDispute();
        dispute.DeclareHardship(Now);
        dispute.Claim(AgentLerato, Now);

        dispute.Events.Select(e => e.Sequence).ShouldBe([1, 2, 3]);
        dispute.TimelineLength.ShouldBe(3);
        dispute.Events[1].Type.ShouldBe(DisputeEventTypes.HardshipDeclared);
    }

    // Money first.

    [Fact]
    public void A_client_who_cannot_cover_essentials_is_moved_up_the_queue()
    {
        var dispute = SubmittedDispute();
        dispute.Priority.ShouldBe(DisputePriority.Standard);

        dispute.DeclareHardship(Later);

        dispute.Priority.ShouldBe(DisputePriority.High);
        dispute.HardshipDeclaredAt.ShouldBe(Later);
        dispute.Events[^1].Type.ShouldBe(DisputeEventTypes.HardshipDeclared);
        dispute.Events[^1].Channel.ShouldBe(ContactChannel.Online);
    }

    [Fact]
    public void Declaring_hardship_twice_changes_nothing()
    {
        var dispute = SubmittedDispute();
        dispute.DeclareHardship(Later);
        var version = dispute.Version;

        dispute.DeclareHardship(Later.AddHours(1));

        dispute.Version.ShouldBe(version);
        dispute.HardshipDeclaredAt.ShouldBe(Later);
    }

    [Fact]
    public void The_client_can_withdraw_consent_and_the_dispute_returns_to_its_normal_place()
    {
        var dispute = SubmittedDispute();
        dispute.DeclareHardship(Later);

        dispute.RemoveHardship(Later.AddHours(1));

        dispute.Priority.ShouldBe(DisputePriority.Standard);
        dispute.HardshipDeclaredAt.ShouldBeNull();
        dispute.Events.Select(e => e.Type).ShouldContain(DisputeEventTypes.HardshipDeclared);
        dispute.Events[^1].Type.ShouldBe(DisputeEventTypes.HardshipRemoved);
    }

    [Fact]
    public void Removing_a_flag_that_was_never_set_is_reported() =>
        Should.Throw<DisputeRuleViolationException>(() => SubmittedDispute().RemoveHardship(Later))
            .Violations.ShouldContain(v => v.Code == "NoHardshipDeclared");

    [Fact]
    public void Hardship_can_be_declared_through_a_consultant()
    {
        var dispute = InReview();
        dispute.DeclareHardship(Later, ClientContact.ThroughConsultant(ContactChannel.Chat, ConsultantThandi));
        dispute.Events[^1].Channel.ShouldBe(ContactChannel.Chat);
    }

    // Scams are handled as scams.

    [Fact]
    public void A_client_tricked_into_paying_by_EFT_can_dispute_it_on_a_faster_route_without_a_chargeback()
    {
        var rule = Policy.RuleFor(DisputeReason.AuthorisedPaymentScam);

        rule.Channels.ShouldBe([TransactionChannel.Eft]);
        rule.ChargebackEligible.ShouldBeFalse();
        rule.ProvisionalCredit.ShouldBe(ProvisionalCredit.None);
        rule.ResolutionDays.ShouldBeLessThan(Policy.RuleFor(DisputeReason.UnauthorisedOrFraud).ResolutionDays);

        var eft = CardPurchase(channel: TransactionChannel.Eft, cardLast4: null);
        var dispute = Dispute.Submit(
            Guid.CreateVersion7(Now), "DSP-2026-000125", CustomerId, eft, DisputeReason.AuthorisedPaymentScam,
            "Someone pretending to be my landlord sent new banking details.", Money.Zar(25_000), Policy, Now);
        dispute.Reason.ShouldBe(DisputeReason.AuthorisedPaymentScam);
    }

    [Fact]
    public void The_scam_route_does_not_apply_to_card_payments() =>
        Policy.ReasonsFor(TransactionChannel.Card).ShouldNotContain(DisputeReason.AuthorisedPaymentScam);

    private static Dispute EndBy(string path)
    {
        switch (path)
        {
            case "Refunded":
                return InStatus(DisputeStatus.Closed);
            case "Withdrawn before review":
                return InStatus(DisputeStatus.Withdrawn);
            case "Withdrawn while answering":
            {
                var dispute = InStatus(DisputeStatus.AwaitingClientInfo);
                dispute.Withdraw(Later);
                return dispute;
            }

            case "Declined and not appealed":
            {
                var dispute = Declined();
                dispute.CloseAfterAppealWindow(Policy, Now.AddDays(60));
                return dispute;
            }

            case "Declined after appeal":
            {
                var dispute = InStatus(DisputeStatus.Appealed);
                dispute.Claim(AgentSipho, Later);
                dispute.Decline(AgentSipho, Explanation, Policy, Later.AddHours(1));
                dispute.CloseAfterAppealWindow(Policy, Later.AddHours(2));
                return dispute;
            }

            case "Credit rejected":
            {
                var dispute = InStatus(DisputeStatus.PendingApproval);
                dispute.RejectCredit(SupervisorJohan, Explanation, Policy, Later);
                dispute.CloseAfterAppealWindow(Policy, Now.AddDays(60));
                return dispute;
            }

            case "Question unanswered":
            {
                var dispute = InStatus(DisputeStatus.AwaitingClientInfo);
                dispute.ExpireInformationRequest(Policy, Now.AddDays(30));
                dispute.CloseAfterAppealWindow(Policy, Now.AddDays(90));
                return dispute;
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(path), path, null);
        }
    }
}
