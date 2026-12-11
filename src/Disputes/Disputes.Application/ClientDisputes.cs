using DisputePortal.Disputes.Domain;

namespace DisputePortal.Disputes.Application;

/// <summary>A transaction as the client sees it, with whether and how it can be disputed.</summary>
/// <param name="Transaction">The transaction from core banking.</param>
/// <param name="DisputeBy">The last date it can be disputed online, for debits that can be disputed at all.</param>
/// <param name="Reasons">The reasons the client can choose for this kind of transaction.</param>
/// <param name="Blockers">Every rule that stops it being disputed now, each with a message for the client.</param>
/// <param name="OpenDispute">The open dispute on it, if there is one.</param>
public sealed record TransactionView(
    TransactionSnapshot Transaction,
    DateOnly? DisputeBy,
    IReadOnlyList<DisputeReason> Reasons,
    IReadOnlyList<RuleViolation> Blockers,
    OpenDispute? OpenDispute)
{
    public bool CanDispute => Blockers.Count == 0 && Reasons.Count > 0;
}

/// <summary>What the client asks for when lodging a dispute.</summary>
/// <param name="TransactionId">The transaction being disputed.</param>
/// <param name="Reason">The reason chosen.</param>
/// <param name="Description">What happened, in the client's words.</param>
/// <param name="AmountMinor">The amount disputed in cents. Null means the whole transaction.</param>
/// <param name="Hardship">The client can't cover essentials without this money.</param>
public sealed record SubmitDisputeCommand(
    string TransactionId,
    DisputeReason Reason,
    string Description,
    long? AmountMinor,
    bool Hardship);

/// <summary>What the client can do with a dispute right now. The app shows only these actions.</summary>
public sealed record ClientActions(
    bool CanWithdraw,
    bool CanAnswer,
    string? Question,
    DateTimeOffset? AnswerBy,
    bool CanAppeal,
    DateOnly? AppealBy,
    bool CanDeclareHardship,
    bool CanRemoveHardship);

/// <summary>
/// The client's side of disputes: their transactions, lodging a dispute, following it and acting on it. Every method
/// takes the client's id from the authenticated session and only ever touches that client's data.
/// </summary>
public sealed class ClientDisputes(IDisputeStore store, ICoreBanking coreBanking, DisputePolicy policy, TimeProvider clock)
{
    /// <summary>The transaction already had a dispute that ended in a refund or a final decline.</summary>
    public const string AlreadyDecidedCode = "AlreadyDecided";

    public Task<CustomerProfile?> FindCustomerAsync(Guid customerId, CancellationToken cancellationToken) =>
        coreBanking.FindCustomerAsync(customerId, cancellationToken);

    /// <summary>The client's transactions, each with whether it can be disputed and, if not, why.</summary>
    public async Task<IReadOnlyList<TransactionView>> ListTransactionsAsync(Guid customerId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var transactions = await coreBanking.ListTransactionsAsync(customerId, cancellationToken);
        var open = (await store.ListOpenAsync(customerId, cancellationToken))
            .ToDictionary(d => d.TransactionId, StringComparer.Ordinal);
        var decided = await DecidedAsync(customerId, cancellationToken);

        return [.. transactions.Select(transaction =>
        {
            var openDispute = open.GetValueOrDefault(transaction.TransactionId);
            List<RuleViolation> blockers = [.. policy.CheckEligibility(transaction, now, openDispute?.Reference)];
            if (decided.GetValueOrDefault(transaction.TransactionId) is { } earlier)
            {
                blockers.Add(AlreadyDecided(earlier));
            }

            var isDebit = transaction.Direction == TransactionDirection.Debit
                && transaction.Channel != TransactionChannel.InternalTransfer;

            return new TransactionView(
                transaction,
                isDebit ? policy.DisputeDeadline(transaction) : null,
                isDebit ? policy.ReasonsFor(transaction.Channel) : [],
                blockers,
                openDispute);
        })];
    }

    /// <summary>
    /// Lodges a dispute. A retry of the same request, or a second tab, finds the open dispute and is refused with its
    /// reference, so a transaction is never disputed twice.
    /// </summary>
    public async Task<Dispute> SubmitAsync(Guid customerId, SubmitDisputeCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var now = clock.GetUtcNow();

        var transaction = await coreBanking.FindTransactionAsync(customerId, command.TransactionId, cancellationToken)
            ?? throw new NotFoundException("That transaction wasn't found on your accounts.");

        var open = (await store.ListOpenAsync(customerId, cancellationToken))
            .FirstOrDefault(d => d.TransactionId == transaction.TransactionId);
        if (open is not null)
        {
            throw new DisputeAlreadyOpenException(open);
        }

        if ((await DecidedAsync(customerId, cancellationToken)).GetValueOrDefault(transaction.TransactionId) is { } earlier)
        {
            throw new DisputeRuleViolationException(AlreadyDecided(earlier));
        }

        var amount = new Money(command.AmountMinor ?? transaction.Amount.Minor, transaction.Amount.Currency);
        var dispute = Dispute.Submit(
            Guid.CreateVersion7(now),
            await store.NextReferenceAsync(now, cancellationToken),
            customerId,
            transaction,
            command.Reason,
            command.Description,
            amount,
            policy,
            now);

        if (command.Hardship)
        {
            // A microsecond later, so the timeline shows the two steps in the order they happened.
            dispute.DeclareHardship(now.AddMicroseconds(1));
        }

        store.Add(dispute);
        await store.SaveAsync(cancellationToken);
        return dispute;
    }

    /// <summary>All the client's disputes, newest first.</summary>
    public Task<IReadOnlyList<Dispute>> ListAsync(Guid customerId, CancellationToken cancellationToken) =>
        store.ListAsync(customerId, cancellationToken);

    /// <summary>One of the client's disputes with its timeline.</summary>
    public async Task<Dispute> GetAsync(Guid customerId, Guid disputeId, CancellationToken cancellationToken) =>
        await store.FindAsync(customerId, disputeId, cancellationToken) ?? throw new NotFoundException();

    /// <summary>What the client can do with the dispute now.</summary>
    public ClientActions ActionsFor(Dispute dispute)
    {
        ArgumentNullException.ThrowIfNull(dispute);
        var today = SouthAfricanCalendar.DateOf(clock.GetUtcNow());
        var isOpen = !DisputeTransitions.InactiveStatuses.Contains(dispute.Status);

        DateOnly? appealBy = dispute is { Status: DisputeStatus.Declined, AppealedAt: null, DeclinedAt: { } declinedAt }
            ? policy.LastDayToAppeal(declinedAt)
            : null;

        var question = dispute.Status == DisputeStatus.AwaitingClientInfo
            ? dispute.Events.Where(e => e.Type == DisputeEventTypes.InformationRequested)
                .MaxBy(e => e.OccurredAt)?.Data.GetValueOrDefault("question")
            : null;

        return new ClientActions(
            CanWithdraw: dispute.Status is DisputeStatus.Submitted or DisputeStatus.AwaitingClientInfo && dispute.DeclinedAt is null,
            CanAnswer: dispute.Status == DisputeStatus.AwaitingClientInfo,
            Question: question,
            AnswerBy: dispute.ClientInfoDueAt,
            CanAppeal: appealBy is { } lastDay && today <= lastDay,
            AppealBy: appealBy,
            CanDeclareHardship: isOpen && dispute.HardshipDeclaredAt is null,
            CanRemoveHardship: isOpen && dispute.HardshipDeclaredAt is not null);
    }

    public Task<Dispute> WithdrawAsync(Guid customerId, Guid disputeId, int expectedVersion, CancellationToken cancellationToken) =>
        ChangeAsync(customerId, disputeId, expectedVersion, (d, now) => d.Withdraw(now), cancellationToken);

    public Task<Dispute> AnswerAsync(Guid customerId, Guid disputeId, int expectedVersion, string answer, CancellationToken cancellationToken) =>
        ChangeAsync(customerId, disputeId, expectedVersion, (d, now) => d.ProvideInformation(answer, now), cancellationToken);

    public Task<Dispute> AppealAsync(Guid customerId, Guid disputeId, int expectedVersion, string grounds, CancellationToken cancellationToken) =>
        ChangeAsync(customerId, disputeId, expectedVersion, (d, now) => d.Appeal(grounds, policy, now), cancellationToken);

    public Task<Dispute> SetHardshipAsync(Guid customerId, Guid disputeId, int expectedVersion, bool hardship, CancellationToken cancellationToken) =>
        ChangeAsync(customerId, disputeId, expectedVersion, (d, now) =>
        {
            if (hardship)
            {
                d.DeclareHardship(now);
            }
            else
            {
                d.RemoveHardship(now);
            }
        }, cancellationToken);

    /// <summary>
    /// The client's disputes that ended in a decision, by transaction. A transaction that was refunded, or declined
    /// with a final decision, cannot be disputed again: the next step after a final decision is the ombud, not a new
    /// dispute. Only a withdrawn dispute leaves the transaction open to dispute again.
    /// </summary>
    private async Task<Dictionary<string, Dispute>> DecidedAsync(Guid customerId, CancellationToken cancellationToken) =>
        (await store.ListAsync(customerId, cancellationToken))
            // A withdrawn dispute counts only if it was withdrawn before any decision. The domain no longer allows
            // withdrawing after one, and this keeps any older record of it from reopening the transaction.
            .Where(d => d.Status == DisputeStatus.Closed || d.DeclinedAt is not null)
            .GroupBy(d => d.TransactionId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

    private RuleViolation AlreadyDecided(Dispute earlier) => earlier.Outcome is DisputeOutcome.Refunded or DisputeOutcome.Reversed
        ? new(AlreadyDecidedCode, $"This transaction was already resolved in your favour ({earlier.Reference}).")
        : new(AlreadyDecidedCode,
            $"We've already made a decision on this transaction ({earlier.Reference}). If you disagree, you can ask the "
            + $"{policy.Options.Ombud.Name} to review it: {policy.Options.Ombud.Website}.");

    /// <summary>
    /// Loads the client's dispute, refuses the change if it is not the version the client was looking at, applies it
    /// and saves it with its audit records.
    /// </summary>
    private async Task<Dispute> ChangeAsync(
        Guid customerId,
        Guid disputeId,
        int expectedVersion,
        Action<Dispute, DateTimeOffset> change,
        CancellationToken cancellationToken)
    {
        var dispute = await GetAsync(customerId, disputeId, cancellationToken);
        if (dispute.Version != expectedVersion)
        {
            throw new DisputeChangedException();
        }

        change(dispute, clock.GetUtcNow());
        await store.SaveAsync(cancellationToken);
        return dispute;
    }
}
