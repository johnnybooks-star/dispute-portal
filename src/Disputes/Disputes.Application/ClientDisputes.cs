using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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

/// <summary>The dispute a lodging request produced.</summary>
/// <param name="Dispute">The dispute, as it is now.</param>
/// <param name="Replayed">
/// True when this request was a retry: the dispute was lodged earlier with the same Idempotency-Key and request.
/// </param>
public sealed record Submission(Dispute Dispute, bool Replayed);

/// <summary>What the client can do with a dispute right now. The app shows only these actions.</summary>
public sealed record ClientActions(
    bool CanWithdraw,
    bool CanAnswer,
    string? Question,
    DateTimeOffset? AnswerBy,
    bool CanAppeal,
    DateOnly? AppealBy,
    bool CanDeclareHardship,
    bool CanRemoveHardship,
    bool CanAddDocument,
    int DocumentsLeft);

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

    /// <summary>
    /// Whether what the client wrote fits the reason they chose, for the transaction they chose. Returns a better
    /// reason to suggest, or null. Nothing is stored and nothing is refused: the client can keep their choice.
    /// </summary>
    public async Task<ReasonSuggestion?> CheckReasonAsync(
        Guid customerId, string transactionId, DisputeReason reason, string? description, CancellationToken cancellationToken)
    {
        var transaction = (IsPlausibleTransactionId(transactionId)
                ? await coreBanking.FindTransactionAsync(customerId, transactionId, cancellationToken)
                : null)
            ?? throw new NotFoundException("We couldn't find that transaction on your accounts.");

        return ReasonCheck.Suggest(reason, description, policy, transaction.Channel);
    }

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
    /// Lodges a dispute. A transaction is never disputed twice: without an Idempotency-Key, a second attempt is refused
    /// with the open dispute's reference. With a key, a retry of the same request gets the dispute the first attempt
    /// created, even when the two arrive at the same moment, and the same key with a different request is refused.
    /// </summary>
    /// <param name="idempotencyKey">The client's key for this request, already checked with <see cref="SubmissionKey.IsValidKey"/>.</param>
    public async Task<Submission> SubmitAsync(
        Guid customerId, SubmitDisputeCommand command, string? idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var key = idempotencyKey is null ? null : new SubmissionKey(idempotencyKey, Fingerprint(command));

        // The usual retry is found here, before any work, so it does not use up a reference number. Correctness does
        // not depend on it: a retry that gets past this point is caught below.
        if (key is not null && await EarlierSubmissionAsync(customerId, key, cancellationToken) is { } earlier)
        {
            return earlier;
        }

        try
        {
            return new Submission(await LodgeAsync(customerId, command, key, cancellationToken), Replayed: false);
        }
        catch (Exception exception) when (key is not null && exception is SubmissionKeyTakenException or DisputeAlreadyOpenException)
        {
            // A retry raced the original and lost, either on the key or on the one open dispute per transaction.
            // If the winner carries the same key, this request was the same lodging: give it the winner's dispute.
            if (await EarlierSubmissionAsync(customerId, key, cancellationToken) is { } winner)
            {
                return winner;
            }

            throw;
        }
    }

    /// <summary>The dispute lodged earlier with this key, or null; refuses a key reused for a different request.</summary>
    private async Task<Submission?> EarlierSubmissionAsync(Guid customerId, SubmissionKey key, CancellationToken cancellationToken)
    {
        var existing = await store.FindBySubmissionKeyAsync(customerId, key.Key, cancellationToken);
        if (existing is null)
        {
            return null;
        }

        return existing.RequestFingerprint == key.RequestFingerprint
            ? new Submission(existing, Replayed: true)
            : throw new SubmissionKeyReusedException();
    }

    private async Task<Dispute> LodgeAsync(
        Guid customerId, SubmitDisputeCommand command, SubmissionKey? key, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();

        var transaction = (IsPlausibleTransactionId(command.TransactionId)
                ? await coreBanking.FindTransactionAsync(customerId, command.TransactionId, cancellationToken)
                : null)
            ?? throw new NotFoundException("We couldn't find that transaction on your accounts.");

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
            now,
            submissionKey: key);

        // Gather what the client's own transactions can show before anyone picks the dispute up. It is one more read
        // of data the client's transactions screen already shows, so it stays on the request path, and the client
        // sees the result as soon as the dispute is lodged.
        // If core banking can't list them right now, the dispute is lodged without the checks: a consultant looks at
        // the client's payments anyway, and a client should never lose a dispute to a slow back-end.
        IReadOnlyList<TransactionSnapshot>? history;
        try
        {
            history = await coreBanking.ListTransactionsAsync(customerId, cancellationToken);
        }
        catch (CoreBankingUnavailableException)
        {
            history = null;
        }

        if (history is not null && AutomaticChecks.For(transaction, command.Reason, history) is { } findings)
        {
            dispute.RecordAutomaticChecks(findings, now);
        }

        if (command.Hardship)
        {
            dispute.DeclareHardship(now);
        }

        store.Add(dispute);
        await store.SaveAsync(cancellationToken);
        return dispute;
    }

    /// <summary>
    /// SHA-256 of the request, so a retry can be told apart from a different request reusing a key. The command is a
    /// record, so its JSON has a fixed property order and the same request always gives the same fingerprint.
    /// </summary>
    private static string Fingerprint(SubmitDisputeCommand command) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(command))));

    /// <summary>All the client's disputes, newest first.</summary>
    public Task<IReadOnlyList<Dispute>> ListAsync(Guid customerId, CancellationToken cancellationToken) =>
        store.ListAsync(customerId, cancellationToken);

    /// <summary>One of the client's disputes with its timeline.</summary>
    public async Task<Dispute> GetAsync(Guid customerId, Guid disputeId, CancellationToken cancellationToken) =>
        await store.FindAsync(customerId, disputeId, cancellationToken) ?? throw new NotFoundException();

    /// <summary>What the client can do with the dispute now.</summary>
    /// <summary>Why the dispute's resolution date is what it is, or null once there is no date to wait for.</summary>
    public string? WhyThisDate(Dispute dispute) => ClientWording.WhyThisDate(dispute, policy);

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
                .MaxBy(e => e.Sequence)?.Data.GetValueOrDefault("question")
            : null;

        return new ClientActions(
            CanWithdraw: dispute.Status is DisputeStatus.Submitted or DisputeStatus.AwaitingClientInfo && dispute.DeclinedAt is null,
            CanAnswer: dispute.Status == DisputeStatus.AwaitingClientInfo,
            Question: question,
            AnswerBy: dispute.ClientInfoDueAt,
            CanAppeal: appealBy is { } lastDay && today <= lastDay,
            AppealBy: appealBy,
            CanDeclareHardship: isOpen && dispute.HardshipDeclaredAt is null,
            CanRemoveHardship: isOpen && dispute.HardshipDeclaredAt is not null,
            CanAddDocument: isOpen && dispute.Evidence.Count < EvidenceRules.MaxFilesPerDispute,
            DocumentsLeft: isOpen ? EvidenceRules.MaxFilesPerDispute - dispute.Evidence.Count : 0);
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

    /// <summary>
    /// Core banking ids are short codes. Anything longer, or with characters an id never has, can't be one of the
    /// client's transactions, so it is treated as not found without being sent on to core banking.
    /// </summary>
    private static bool IsPlausibleTransactionId(string? transactionId) =>
        transactionId is { Length: > 0 and <= 64 } && transactionId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private RuleViolation AlreadyDecided(Dispute earlier) => earlier.Outcome is DisputeOutcome.Refunded or DisputeOutcome.Reversed
        ? new(AlreadyDecidedCode, $"This transaction was already resolved in your favour ({earlier.Reference}).")
        : new(AlreadyDecidedCode,
            $"We've already made a decision on this transaction ({earlier.Reference}), so it can't be disputed again. "
            + $"If you still disagree, the {policy.Options.Ombud.Name} can review it independently and free of charge: "
            + $"{policy.Options.Ombud.Website}.");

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
