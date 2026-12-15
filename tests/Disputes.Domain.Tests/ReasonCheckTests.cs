using static DisputePortal.Disputes.Domain.Tests.TestData;

namespace DisputePortal.Disputes.Domain.Tests;

/// <summary>
/// The check that what the client wrote fits the reason they chose. It only ever suggests: the client can keep their
/// choice, and the consultant still decides.
/// </summary>
public sealed class ReasonCheckTests
{
    private static readonly IReadOnlyList<DisputeReason> CardReasons = Policy.ReasonsFor(TransactionChannel.Card);

    [Theory]
    [InlineData("i cancelled this subscription", DisputeReason.CancelledRecurringStillCharged)]
    [InlineData("I unsubscribed in October but they still take money", DisputeReason.CancelledRecurringStillCharged)]
    [InlineData("The same order went through twice.", DisputeReason.DuplicateCharge)]
    [InlineData("I was double charged for one pair of shoes", DisputeReason.DuplicateCharge)]
    [InlineData("The parcel never arrived and the shop stopped answering.", DisputeReason.GoodsOrServicesNotReceived)]
    [InlineData("It was R80 but I was charged R120, I was overcharged", DisputeReason.IncorrectAmount)]
    [InlineData("I don't recognise this payment, my card was stolen", DisputeReason.UnauthorisedOrFraud)]
    public void A_description_that_clearly_fits_another_reason_gets_a_suggestion(string description, DisputeReason expected)
    {
        // Every case is checked against a reason that does not fit it.
        var chosen = expected == DisputeReason.UnauthorisedOrFraud ? DisputeReason.DuplicateCharge : DisputeReason.UnauthorisedOrFraud;

        var suggestion = ReasonCheck.Suggest(chosen, description, CardReasons).ShouldNotBeNull();

        suggestion.Reason.ShouldBe(expected);
        suggestion.Message.ShouldContain(ClientWording.ReasonLabel(expected));
    }

    [Fact]
    public void The_suggestion_is_kind_and_leaves_the_choice_with_the_client()
    {
        var suggestion = ReasonCheck.Suggest(DisputeReason.UnauthorisedOrFraud, "i cancelled this subscription", CardReasons)
            .ShouldNotBeNull();

        suggestion.Message.ShouldBe(
            "From what you've written, \"I cancelled, but I'm still being charged\" may describe this better. Choosing "
            + "the closest reason helps us check the right records. If your choice is right, you can keep it.");
    }

    [Fact]
    public void A_description_that_fits_the_chosen_reason_gets_no_suggestion() =>
        ReasonCheck.Suggest(DisputeReason.DuplicateCharge, "I was charged twice for the same order", CardReasons).ShouldBeNull();

    [Fact]
    public void A_description_that_also_fits_the_chosen_reason_is_left_alone()
    {
        // "Twice" points to a duplicate, but the client also says they don't recognise it: their choice stands.
        ReasonCheck.Suggest(DisputeReason.UnauthorisedOrFraud, "I don't recognise this, and it went through twice", CardReasons)
            .ShouldBeNull();
    }

    [Theory]
    [InlineData("Something is wrong with this payment.")]
    [InlineData("Please check it")]
    public void A_description_with_no_clear_signal_gets_no_suggestion(string description) =>
        ReasonCheck.Suggest(DisputeReason.UnauthorisedOrFraud, description, CardReasons).ShouldBeNull();

    [Fact]
    public void Two_equally_likely_reasons_give_no_suggestion_rather_than_a_guess() =>
        ReasonCheck.Suggest(DisputeReason.CashNotDispensed, "charged twice and it never arrived", CardReasons).ShouldBeNull();

    [Fact]
    public void A_reason_that_does_not_apply_to_the_transaction_is_never_suggested()
    {
        // A duplicate charge is a card reason; an EFT can't be disputed that way.
        var eftReasons = Policy.ReasonsFor(TransactionChannel.Eft);
        eftReasons.ShouldNotContain(DisputeReason.DuplicateCharge);

        ReasonCheck.Suggest(DisputeReason.UnauthorisedOrFraud, "It went off twice", eftReasons).ShouldBeNull();
    }

    [Fact]
    public void A_description_longer_than_a_dispute_allows_is_not_read()
    {
        // Lodging refuses it anyway; reading it would only spend time on text that can never be lodged.
        var tooLong = "i cancelled " + new string('x', Dispute.MaxDescriptionLength);

        ReasonCheck.Suggest(DisputeReason.UnauthorisedOrFraud, tooLong, CardReasons).ShouldBeNull();
    }

    [Fact]
    public void Case_and_spacing_do_not_matter() =>
        ReasonCheck.Suggest(DisputeReason.UnauthorisedOrFraud, "  I  CANCELLED   my gym  ", CardReasons)
            .ShouldNotBeNull().Reason.ShouldBe(DisputeReason.CancelledRecurringStillCharged);
}
