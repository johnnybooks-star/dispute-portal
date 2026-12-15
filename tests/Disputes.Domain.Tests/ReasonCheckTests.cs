using static DisputePortal.Disputes.Domain.Tests.TestData;

namespace DisputePortal.Disputes.Domain.Tests;

/// <summary>
/// The check that what the client wrote fits the reason they chose. It only ever suggests: the client can keep their
/// choice, and the consultant still decides.
/// </summary>
public sealed class ReasonCheckTests
{
    private static ReasonSuggestion? Suggest(DisputeReason chosen, string? description, TransactionChannel channel = TransactionChannel.Card) =>
        ReasonCheck.Suggest(chosen, description, Policy, channel);

    [Theory]
    [InlineData("i cancelled this subscription", DisputeReason.UnauthorisedOrFraud, DisputeReason.CancelledRecurringStillCharged)]
    [InlineData("I unsubscribed in October but they still take money", DisputeReason.UnauthorisedOrFraud, DisputeReason.CancelledRecurringStillCharged)]
    [InlineData("The same order went through twice.", DisputeReason.UnauthorisedOrFraud, DisputeReason.DuplicateCharge)]
    [InlineData("I was double charged for one pair of shoes", DisputeReason.IncorrectAmount, DisputeReason.DuplicateCharge)]
    [InlineData("It was R80 but I was charged R120, I was overcharged", DisputeReason.GoodsOrServicesNotReceived, DisputeReason.IncorrectAmount)]
    [InlineData("I don't recognise this payment, my card was stolen", DisputeReason.DuplicateCharge, DisputeReason.UnauthorisedOrFraud)]
    public void A_description_that_clearly_fits_another_reason_gets_a_suggestion(string description, DisputeReason chosen, DisputeReason expected)
    {
        var suggestion = Suggest(chosen, description).ShouldNotBeNull();

        suggestion.Reason.ShouldBe(expected);
        suggestion.Message.ShouldContain(ClientWording.ReasonLabel(expected));
    }

    [Fact]
    public void The_suggestion_is_kind_and_leaves_the_choice_with_the_client() =>
        Suggest(DisputeReason.UnauthorisedOrFraud, "i cancelled this subscription").ShouldNotBeNull().Message.ShouldBe(
            "From what you've written, \"I cancelled, but I'm still being charged\" may describe this better. Choosing "
            + "the closest reason helps us check the right records. If your choice is right, you can keep it.");

    [Theory]
    [InlineData(DisputeReason.UnauthorisedOrFraud, "This is a scam, I have no idea who this is.", TransactionChannel.Eft)]
    [InlineData(DisputeReason.UnauthorisedOrFraud, "The parcel never arrived.", TransactionChannel.Card)]
    [InlineData(DisputeReason.DuplicateCharge, "I was overcharged, it was the wrong amount", TransactionChannel.Card)]
    public void Nothing_is_suggested_that_would_return_less_money_than_the_client_s_choice(
        DisputeReason chosen, string description, TransactionChannel channel)
    {
        // A fraud victim nudged to "tricked into paying" would lose the provisional credit. Whether a claim with less
        // money back is the right one is for the consultant to decide, not a suggestion.
        Suggest(chosen, description, channel).ShouldBeNull();
    }

    [Theory]
    [InlineData(DisputeReason.UnauthorisedOrFraud, "I never signed up and didn't cancel anything")]
    [InlineData(DisputeReason.GoodsOrServicesNotReceived, "The service did not meet what was promised")]
    [InlineData(DisputeReason.IncorrectAmount, "I double checked my slip, it was R350 but I paid R450")]
    [InlineData(DisputeReason.GoodsOrServicesNotReceived, "The merchant cancelled my order and kept the money")]
    [InlineData(DisputeReason.IncorrectAmount, "This was too much for a coffee")]
    public void Negation_parts_of_words_and_loose_phrases_do_not_trigger_a_suggestion(DisputeReason chosen, string description) =>
        Suggest(chosen, description).ShouldBeNull();

    [Fact]
    public void A_description_that_fits_the_chosen_reason_gets_no_suggestion() =>
        Suggest(DisputeReason.DuplicateCharge, "I was charged twice for the same order").ShouldBeNull();

    [Fact]
    public void A_description_that_also_fits_the_chosen_reason_is_left_alone() =>
        Suggest(DisputeReason.UnauthorisedOrFraud, "I don't recognise this, and it went through twice").ShouldBeNull();

    [Theory]
    [InlineData("Something is wrong with this payment.")]
    [InlineData("Please check it")]
    public void A_description_with_no_clear_signal_gets_no_suggestion(string description) =>
        Suggest(DisputeReason.UnauthorisedOrFraud, description).ShouldBeNull();

    [Fact]
    public void Two_equally_likely_reasons_give_no_suggestion_rather_than_a_guess() =>
        Suggest(DisputeReason.UnauthorisedOrFraud, "it went through twice and I cancelled it last month").ShouldBeNull();

    [Fact]
    public void A_reason_that_does_not_apply_to_the_transaction_is_never_suggested()
    {
        // A duplicate charge is a card reason; an EFT can't be disputed that way.
        Policy.ReasonsFor(TransactionChannel.Eft).ShouldNotContain(DisputeReason.DuplicateCharge);

        Suggest(DisputeReason.UnauthorisedOrFraud, "It went off twice", TransactionChannel.Eft).ShouldBeNull();
    }

    [Fact]
    public void A_description_longer_than_a_dispute_allows_is_not_read() =>
        Suggest(DisputeReason.UnauthorisedOrFraud, "i cancelled " + new string('x', Dispute.MaxDescriptionLength)).ShouldBeNull();

    [Fact]
    public void Case_spacing_and_curly_apostrophes_do_not_matter() =>
        Suggest(DisputeReason.DuplicateCharge, "  I  DON’T   recognise  it ").ShouldNotBeNull()
            .Reason.ShouldBe(DisputeReason.UnauthorisedOrFraud);
}
