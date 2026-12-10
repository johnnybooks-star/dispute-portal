using System.Globalization;

namespace DisputePortal.Disputes.Domain;

/// <summary>
/// A client's claim that a transaction is wrong, and everything that happens to it until it ends.
/// </summary>
/// <remarks>
/// <para>
/// This is the aggregate root: all changes go through its methods, which enforce the business rules and the state
/// machine in <see cref="DisputeTransitions"/>. Each change appends an event to <see cref="Events"/> (the timeline)
/// and increments <see cref="Version"/>, which the database uses for optimistic concurrency and the API exposes as
/// an ETag.
/// </para>
/// <para>
/// Methods take the current time as a parameter instead of reading the clock, so behaviour is deterministic and easy
/// to test. The application layer supplies the time from <see cref="TimeProvider"/>.
/// </para>
/// </remarks>
public sealed class Dispute
{
    public const int MaxDescriptionLength = 2000;
    public const int MaxNoteLength = 2000;

    private readonly List<DisputeEvent> _events = [];

    // Used by the persistence layer when loading disputes.
    private Dispute()
    {
    }

    public Guid Id { get; private set; }

    /// <summary>Human-friendly reference such as DSP-2026-000123. Never used for authorisation.</summary>
    public string Reference { get; private set; } = string.Empty;

    public Guid CustomerId { get; private set; }

    public string AccountId { get; private set; } = string.Empty;

    public string TransactionId { get; private set; } = string.Empty;

    /// <summary>The transaction as it was when the dispute was lodged.</summary>
    public TransactionSnapshot Transaction { get; private set; } = null!;

    public DisputeReason Reason { get; private set; }

    public string Description { get; private set; } = string.Empty;

    public Money DisputedAmount { get; private set; }

    public DisputeStatus Status { get; private set; }

    public DisputeOutcome? Outcome { get; private set; }

    public Guid? AssignedAgentId { get; private set; }

    /// <summary>The agent who declined the dispute. An appeal must be reviewed by someone else.</summary>
    public Guid? DeclinedByAgentId { get; private set; }

    public DateTimeOffset? DeclinedAt { get; private set; }

    /// <summary>When the client's answer to a request for information is due, while one is outstanding.</summary>
    public DateTimeOffset? ClientInfoDueAt { get; private set; }

    /// <summary>When the dispute must be resolved. Shown to the client as the expected resolution date.</summary>
    public DateTimeOffset SlaDueAt { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public DateTimeOffset? ClosedAt { get; private set; }

    /// <summary>Incremented on every change; used for optimistic concurrency.</summary>
    public int Version { get; private set; }

    /// <summary>The timeline, oldest first. Includes events loaded from storage and any added since.</summary>
    public IReadOnlyList<DisputeEvent> Events => _events;

    /// <summary>
    /// Lodges a new dispute. The transaction must pass every eligibility rule except "one open dispute per
    /// transaction", which the application checks for a friendly message and the database enforces against races.
    /// </summary>
    public static Dispute Submit(
        Guid id,
        string reference,
        Guid customerId,
        TransactionSnapshot transaction,
        DisputeReason reason,
        string description,
        Money amount,
        DisputePolicy policy,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentException.ThrowIfNullOrWhiteSpace(reference);

        var violations = policy.CheckEligibility(transaction, now, requestedAmount: amount).ToList();
        if (!policy.RuleFor(reason).Channels.Contains(transaction.Channel))
        {
            violations.Add(new(DisputePolicy.ReasonNotAllowed, "This reason doesn't apply to this kind of transaction."));
        }

        if (violations.Count > 0)
        {
            throw new DisputeRuleViolationException(violations);
        }

        if (transaction.CardLast4 is { } last4 && (last4.Length != 4 || !last4.All(char.IsAsciiDigit)))
        {
            throw new ArgumentException("Only the last four digits of a card may be stored.", nameof(transaction));
        }

        var dispute = new Dispute
        {
            Id = id,
            Reference = reference,
            CustomerId = customerId,
            AccountId = transaction.AccountId,
            TransactionId = transaction.TransactionId,
            Transaction = transaction,
            Reason = reason,
            Description = RequireText(description, MaxDescriptionLength, nameof(description)),
            DisputedAmount = amount,
            Status = DisputeStatus.Submitted,
            SlaDueAt = policy.ResolutionDueAt(reason, now),
            CreatedAt = now,
            UpdatedAt = now,
        };

        dispute.Record(DisputeEventTypes.Submitted, Actor.Client(customerId), now, new()
        {
            ["reason"] = reason.ToString(),
            ["transactionId"] = transaction.TransactionId,
            ["amountMinor"] = amount.Minor.ToString(CultureInfo.InvariantCulture),
            ["currency"] = amount.Currency,
            ["slaDueAt"] = Format(dispute.SlaDueAt),
        });

        return dispute;
    }

    /// <summary>An agent takes the case from the queue. An appealed case must go to a different agent.</summary>
    public void Claim(Guid agentId, DateTimeOffset now)
    {
        if (Status == DisputeStatus.Appealed && agentId == DeclinedByAgentId)
        {
            throw new DisputeRuleViolationException(new RuleViolation(
                "AppealNeedsDifferentAgent", "An appeal must be reviewed by a different agent from the one who declined it."));
        }

        TransitionTo(DisputeStatus.InReview, DisputeEventTypes.CaseClaimed, Actor.Agent(agentId), now);
        AssignedAgentId = agentId;
    }

    /// <summary>The assigned agent asks the client for more information. The client has a few business days to answer.</summary>
    public void RequestInformation(Guid agentId, string question, DisputePolicy policy, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(policy);
        EnsureAssignedTo(agentId);
        var text = RequireText(question, MaxNoteLength, nameof(question));
        var dueAt = policy.ClientInfoDueAt(now);

        TransitionTo(DisputeStatus.AwaitingClientInfo, DisputeEventTypes.InformationRequested, Actor.Agent(agentId), now,
            new() { ["question"] = text, ["dueAt"] = Format(dueAt) });
        ClientInfoDueAt = dueAt;
    }

    /// <summary>The client answers a request for information, and the case goes back to the agent.</summary>
    public void ProvideInformation(string answer, DateTimeOffset now)
    {
        var text = RequireText(answer, MaxNoteLength, nameof(answer));
        TransitionTo(DisputeStatus.InReview, DisputeEventTypes.InformationProvided, Actor.Client(CustomerId), now,
            new() { ["answer"] = text });
        ClientInfoDueAt = null;
    }

    /// <summary>The client did not answer in time, so the dispute is declined. Run by the SLA sweeper.</summary>
    public void ExpireInformationRequest(DateTimeOffset now)
    {
        if (ClientInfoDueAt is not { } dueAt || now <= dueAt)
        {
            throw new DisputeRuleViolationException(new RuleViolation(
                "InformationNotOverdue", "The client still has time to answer the request for information."));
        }

        TransitionTo(DisputeStatus.Declined, DisputeEventTypes.InformationRequestExpired, Actor.System("sla-sweeper"), now);
        MarkDeclined(AssignedAgentId, now);
    }

    /// <summary>The client withdraws the dispute. Only possible before a decision is made.</summary>
    public void Withdraw(DateTimeOffset now)
    {
        TransitionTo(DisputeStatus.Withdrawn, DisputeEventTypes.Withdrawn, Actor.Client(CustomerId), now);
        End(DisputeOutcome.Withdrawn, now);
    }

    /// <summary>
    /// The assigned agent decides in the client's favour. A credit above the approval threshold needs a supervisor
    /// (maker-checker); otherwise the dispute is upheld straight away.
    /// </summary>
    public void Uphold(Guid agentId, DisputePolicy policy, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(policy);
        EnsureAssignedTo(agentId);

        if (DisputedAmount > policy.ApprovalThreshold)
        {
            TransitionTo(DisputeStatus.PendingApproval, DisputeEventTypes.CreditApprovalRequested, Actor.Agent(agentId), now,
                new() { ["amountMinor"] = DisputedAmount.Minor.ToString(CultureInfo.InvariantCulture) });
            return;
        }

        TransitionTo(DisputeStatus.Upheld, DisputeEventTypes.Upheld, Actor.Agent(agentId), now);
    }

    /// <summary>A supervisor approves the credit. The supervisor must not be the agent who requested it (four eyes).</summary>
    public void ApproveCredit(Guid supervisorId, DateTimeOffset now)
    {
        EnsureFourEyes(supervisorId);
        TransitionTo(DisputeStatus.Upheld, DisputeEventTypes.CreditApproved, Actor.Supervisor(supervisorId), now);
    }

    /// <summary>A supervisor rejects the credit, which declines the dispute. Same four-eyes rule as approval.</summary>
    public void RejectCredit(Guid supervisorId, string reason, DateTimeOffset now)
    {
        EnsureFourEyes(supervisorId);
        var text = RequireText(reason, MaxNoteLength, nameof(reason));
        TransitionTo(DisputeStatus.Declined, DisputeEventTypes.CreditRejected, Actor.Supervisor(supervisorId), now,
            new() { ["reason"] = text });
        MarkDeclined(AssignedAgentId, now);
    }

    /// <summary>The assigned agent declines the dispute, with a reason the client will see.</summary>
    public void Decline(Guid agentId, string reason, DateTimeOffset now)
    {
        EnsureAssignedTo(agentId);
        var text = RequireText(reason, MaxNoteLength, nameof(reason));
        TransitionTo(DisputeStatus.Declined, DisputeEventTypes.Declined, Actor.Agent(agentId), now, new() { ["reason"] = text });
        MarkDeclined(agentId, now);
    }

    /// <summary>The client appeals a decline within the appeal window. A new resolution date applies.</summary>
    public void Appeal(string grounds, DisputePolicy policy, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (Status == DisputeStatus.Declined && DeclinedAt is { } declinedAt && now > policy.AppealDeadline(declinedAt))
        {
            throw new DisputeRuleViolationException(new RuleViolation(
                "AppealWindowClosed", string.Create(CultureInfo.InvariantCulture,
                    $"Disputes can only be appealed within {policy.Options.AppealWindowDays} days of being declined.")));
        }

        var text = RequireText(grounds, MaxNoteLength, nameof(grounds));
        var dueAt = policy.ResolutionDueAt(Reason, now);
        TransitionTo(DisputeStatus.Appealed, DisputeEventTypes.Appealed, Actor.Client(CustomerId), now,
            new() { ["grounds"] = text, ["slaDueAt"] = Format(dueAt) });
        AssignedAgentId = null;
        SlaDueAt = dueAt;
    }

    /// <summary>Closes an upheld dispute once the money has been returned. Run by the resolution saga.</summary>
    public void CompleteResolution(DisputeOutcome outcome, DateTimeOffset now)
    {
        if (outcome is not (DisputeOutcome.Refunded or DisputeOutcome.Reversed))
        {
            throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "An upheld dispute ends as Refunded or Reversed.");
        }

        if (Status != DisputeStatus.Upheld)
        {
            throw new InvalidDisputeTransitionException(Status, DisputeStatus.Closed);
        }

        TransitionTo(DisputeStatus.Closed, DisputeEventTypes.Closed, Actor.System("resolution-saga"), now,
            new() { ["outcome"] = outcome.ToString() });
        End(outcome, now);
    }

    /// <summary>Closes a declined dispute once the appeal window has passed. Run by the SLA sweeper.</summary>
    public void CloseAfterAppealWindow(DisputePolicy policy, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (Status != DisputeStatus.Declined)
        {
            throw new InvalidDisputeTransitionException(Status, DisputeStatus.Closed);
        }

        if (DeclinedAt is { } declinedAt && now <= policy.AppealDeadline(declinedAt))
        {
            throw new DisputeRuleViolationException(new RuleViolation(
                "AppealWindowOpen", "The client can still appeal this dispute."));
        }

        TransitionTo(DisputeStatus.Closed, DisputeEventTypes.Closed, Actor.System("sla-sweeper"), now,
            new() { ["outcome"] = nameof(DisputeOutcome.Declined) });
        End(DisputeOutcome.Declined, now);
    }

    /// <summary>The single place where the status changes: checks the state machine, then records the event.</summary>
    private void TransitionTo(
        DisputeStatus target,
        string eventType,
        Actor actor,
        DateTimeOffset now,
        Dictionary<string, string>? data = null)
    {
        if (!DisputeTransitions.IsAllowed(Status, target))
        {
            throw new InvalidDisputeTransitionException(Status, target);
        }

        var from = Status;
        Status = target;
        UpdatedAt = now;
        Version++;

        data ??= [];
        data["from"] = from.ToString();
        data["to"] = target.ToString();
        Record(eventType, actor, now, data);
    }

    private void Record(string eventType, Actor actor, DateTimeOffset now, Dictionary<string, string> data) =>
        _events.Add(new DisputeEvent(Id, eventType, actor, now, data));

    private void MarkDeclined(Guid? agentId, DateTimeOffset now)
    {
        DeclinedByAgentId = agentId;
        DeclinedAt = now;
        ClientInfoDueAt = null;
    }

    private void End(DisputeOutcome outcome, DateTimeOffset now)
    {
        Outcome = outcome;
        ClosedAt = now;
    }

    private void EnsureAssignedTo(Guid agentId)
    {
        if (AssignedAgentId != agentId)
        {
            throw new DisputeRuleViolationException(new RuleViolation(
                "NotAssignedAgent", "Only the agent assigned to this dispute can do that."));
        }
    }

    private void EnsureFourEyes(Guid supervisorId)
    {
        if (supervisorId == AssignedAgentId)
        {
            throw new DisputeRuleViolationException(new RuleViolation(
                "FourEyesRequired", "A credit must be approved by someone other than the agent who requested it."));
        }
    }

    private static string RequireText(string? text, int maxLength, string parameterName)
    {
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            throw new DisputeRuleViolationException(new RuleViolation("TextRequired", "Please add some detail."));
        }

        if (trimmed.Length > maxLength)
        {
            throw new DisputeRuleViolationException(new RuleViolation("TextTooLong", string.Create(
                CultureInfo.InvariantCulture, $"Please keep {parameterName} to {maxLength} characters or fewer.")));
        }

        return trimmed;
    }

    private static string Format(DateTimeOffset moment) => moment.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
}
