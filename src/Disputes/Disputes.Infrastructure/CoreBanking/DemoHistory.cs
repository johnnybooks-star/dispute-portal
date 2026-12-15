using DisputePortal.Disputes.Application;
using DisputePortal.Disputes.Domain;
using DisputePortal.Disputes.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DisputePortal.Disputes.Infrastructure.CoreBanking;

/// <summary>
/// Past disputes for the demo client, so the history view has something to show the first time the portal is opened:
/// one refunded, one declined after an appeal, one withdrawn, one still open with a moved resolution date, one waiting
/// for the client's answer, and one declined that can still be appealed.
/// </summary>
/// <remarks>
/// Every dispute is built through the domain's own methods at times in the past, so each one has gone through the same
/// rules, timeline events and audit records as a real dispute. Nothing is inserted directly. Running it again changes
/// nothing once the client has disputes. All people and text are fictional.
/// </remarks>
public static class DemoHistory
{
    // Fictional consultants.
    private static readonly Guid AgentLerato = Guid.Parse("0193f1a2-5a1e-7000-8000-00000000a001");
    private static readonly Guid AgentSipho = Guid.Parse("0193f1a2-5a1e-7000-8000-00000000a002");

    /// <summary>Adds the demo history if the demo client has no disputes yet. Run by the API's --seed-demo command.</summary>
    public static async Task SeedDemoHistoryAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DisputesDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<TimeProvider>();
        var policy = scope.ServiceProvider.GetRequiredService<DisputePolicy>();
        var customerId = SimulatedCoreBanking.DemoCustomerId;

        if (await db.Disputes.AnyAsync(d => d.CustomerId == customerId, cancellationToken))
        {
            return;
        }

        var bank = new SimulatedCoreBanking(clock);
        var now = clock.GetUtcNow();

        async Task<Dispute> LodgeAsync(string transactionId, DisputeReason reason, string description, long? cents, DateTimeOffset at)
        {
            var transaction = await bank.FindTransactionAsync(customerId, transactionId, cancellationToken)
                ?? throw new InvalidOperationException($"Demo transaction {transactionId} is missing.");
            var reference = await DisputeReferences.NextAsync(db, at, cancellationToken);
            var amount = cents is { } value ? Money.Zar(value) : transaction.Amount;
            return Dispute.Submit(Guid.CreateVersion7(at), reference, customerId, transaction, reason, description, amount, policy, at);
        }

        // Refunded: the goods never arrived.
        var lodged = now.AddDays(-44);
        var refunded = await LodgeAsync("TXN-D001-0113", DisputeReason.GoodsOrServicesNotReceived,
            "I ordered a Bluetooth speaker and it never arrived. The shop stopped answering my emails.", null, lodged);
        refunded.Claim(AgentLerato, lodged.AddHours(2));
        refunded.Uphold(AgentLerato, policy, lodged.AddDays(1));
        refunded.CompleteResolution(DisputeOutcome.Refunded, lodged.AddDays(3));

        // Declined, appealed and declined again: a final decision, with the ombud's details.
        lodged = now.AddDays(-49);
        var final = await LodgeAsync("TXN-D001-0114", DisputeReason.UnauthorisedOrFraud,
            "I was at home in Soweto when this card payment was made in Midrand.", null, lodged);
        final.Claim(AgentLerato, lodged.AddHours(1));
        final.RequestInformation(AgentLerato,
            "To help us look into this, could you tell us whether your card was with you that day, and whether anyone "
            + "else ever uses it?", policy, lodged.AddHours(2));
        final.ProvideInformation("Yes, it was in my wallet. Nobody else uses it.", lodged.AddDays(1));
        final.Decline(AgentLerato, new DeclineExplanation(
                "Thank you for answering our question. The card scheme's records show the payment was made with your "
                + "card and your PIN, and your card was with you that day, so we couldn't find a sign that someone else made it.",
                "The card scheme's record of the payment, the PIN check and your answer to our question."),
            policy, lodged.AddDays(3));
        final.Appeal("Someone may have seen my PIN when I paid at a shop the day before.", policy, lodged.AddDays(5));
        final.Claim(AgentSipho, lodged.AddDays(6));
        final.Decline(AgentSipho, new DeclineExplanation(
                "Thank you for telling us more. We looked at everything again carefully, but we found no sign that your "
                + "card was copied, and the payment matches the fuel purchases you usually make. If you think someone may "
                + "have seen your PIN, we'd suggest changing it as soon as you can.",
                "Your appeal, the card scheme's records and your card payments over the last six months."),
            policy, lodged.AddDays(10));
        final.CloseAfterAppealWindow(policy, lodged.AddDays(10).AddHours(1));

        // Withdrawn by the client after the cafe refunded the difference.
        lodged = now.AddDays(-39);
        var withdrawn = await LodgeAsync("TXN-D001-0112", DisputeReason.IncorrectAmount,
            "I was charged R120 for an order that came to R80.", 4_000, lodged);
        withdrawn.Withdraw(lodged.AddDays(1));

        // Still open: the consultant moved the date, with a reason the client can see.
        lodged = now.AddDays(-24);
        var open = await LodgeAsync("TXN-D001-0110", DisputeReason.IncorrectAmount,
            "The sign at the entrance says R30 for the day, but I was charged R60.", 3_000, lodged);
        open.Claim(AgentLerato, lodged.AddHours(2));
        open.ChangeResolutionDate(AgentLerato, open.SlaDueAt.AddDays(10),
            "We're sorry for the wait. We're still waiting for the parking operator's records, and they have 10 more "
            + "days to send them.", policy, lodged.AddDays(3));

        // Waiting for the client's answer: shows the question and the answer form.
        lodged = now.AddDays(-6);
        var question = await LodgeAsync("TXN-D001-0109", DisputeReason.CancelledRecurringStillCharged,
            "I cancelled my gym membership in October, but they still took the debit order.", null, lodged);
        question.Claim(AgentSipho, lodged.AddHours(3));
        question.RequestInformation(AgentSipho,
            "Thank you for letting us know. Could you tell us the date you cancelled, and how you let the gym know?",
            policy, now.AddHours(-2));

        // Declined, and the client can still appeal: shows the appeal date and the appeal form.
        lodged = now.AddDays(-20);
        var appealable = await LodgeAsync("TXN-D001-0116", DisputeReason.GoodsOrServicesNotReceived,
            "The airline cancelled my flight and promised a refund that never came.", null, lodged);
        appealable.Claim(AgentLerato, lodged.AddHours(2));
        appealable.Decline(AgentLerato, new DeclineExplanation(
                "Thank you for your patience while we looked into this. The airline's records show the refund for the "
                + "cancelled flight was paid back to your card, so the money has already been returned to you.",
                "The airline's refund record and your card statement."),
            policy, now.AddDays(-3));

        db.Disputes.AddRange(refunded, final, withdrawn, open, question, appealable);
        await db.SaveChangesAsync(cancellationToken);
    }
}
