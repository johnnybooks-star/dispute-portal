using static DisputePortal.Disputes.Domain.Tests.TestData;

namespace DisputePortal.Disputes.Domain.Tests;

/// <summary>
/// A date the client can rely on comes with the reason for it: why this kind of dispute takes as long as it does, and
/// what changed it since, so a client never has to phone to ask why their date is weeks away.
/// </summary>
public sealed class WhyThisDateTests
{
    public static TheoryData<DisputeReason> Reasons => [.. Enum.GetValues<DisputeReason>()];

    [Theory]
    [MemberData(nameof(Reasons))]
    public void Every_reason_says_how_long_it_takes_and_why(DisputeReason reason)
    {
        var days = Policy.RuleFor(reason).ResolutionDays;

        var text = ClientWording.WhyThisDate(reason, days, ResolutionRound.Lodged, maxMoveDays: 30, urgent: false);

        text.ShouldStartWith($"We give you an answer within {days} days for this kind of dispute, because ");
        text.ShouldContain("weekend or public holiday");
    }

    [Fact]
    public void Each_reason_has_its_own_explanation()
    {
        var texts = Enum.GetValues<DisputeReason>()
            .Select(r => ClientWording.WhyThisDate(r, 30, ResolutionRound.Lodged, 30, urgent: false))
            .ToList();

        texts.Distinct().Count().ShouldBe(texts.Count);
    }

    [Fact]
    public void A_lodged_dispute_explains_its_date_from_its_reason()
    {
        var dispute = SubmittedDispute(reason: DisputeReason.GoodsOrServicesNotReceived);

        var text = ClientWording.WhyThisDate(dispute, Policy).ShouldNotBeNull();

        text.ShouldContain("within 45 days");
        text.ShouldContain("merchant");
    }

    [Fact]
    public void A_moved_date_points_to_the_reason_and_the_limit()
    {
        var dispute = InReview();
        dispute.ChangeResolutionDate(AgentLerato, dispute.SlaDueAt.AddDays(7), "The merchant has 10 more days.", Policy, Now.AddDays(2));

        var text = ClientWording.WhyThisDate(dispute, Policy).ShouldNotBeNull();

        text.ShouldContain("We moved this date");
        text.ShouldContain("30 days");
    }

    [Fact]
    public void An_appeal_explains_that_the_date_was_set_again_from_the_appeal()
    {
        var dispute = Declined();
        dispute.Appeal("The merchant confirmed it was one order.", Policy, Now.AddDays(1));

        ClientWording.WhyThisDate(dispute, Policy).ShouldNotBeNull().ShouldContain("from the day we received your appeal");
    }

    [Fact]
    public void An_urgent_dispute_is_told_it_is_dealt_with_first_but_the_latest_date_stays()
    {
        var dispute = SubmittedDispute();
        dispute.DeclareHardship(Now.AddMinutes(5));

        ClientWording.WhyThisDate(dispute, Policy).ShouldNotBeNull().ShouldContain("we deal with it first");
    }

    [Fact]
    public void A_decided_dispute_has_no_date_to_explain()
    {
        ClientWording.WhyThisDate(Declined(), Policy).ShouldBeNull();
    }
}
