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
    private readonly List<EvidenceFile> _evidence = [];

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

    /// <summary>The agent who asked for a credit above the threshold to be approved (the "maker").</summary>
    public Guid? ApprovalRequestedBy { get; private set; }

    /// <summary>The supervisor who approved or rejected that credit (the "checker"). Never the same person as the maker.</summary>
    public Guid? ApprovalDecidedBy { get; private set; }

    /// <summary>When the client appealed. A dispute can be appealed once; after that the client can go to the ombud.</summary>
    public DateTimeOffset? AppealedAt { get; private set; }

    /// <summary>
    /// When the client told us they can't cover essentials without this money. Stored as a flag and a time only: the
    /// client's circumstances are not recorded.
    /// </summary>
    public DateTimeOffset? HardshipDeclaredAt { get; private set; }

    /// <summary>Where the dispute sits in the agent queue.</summary>
    public DisputePriority Priority { get; private set; }

    /// <summary>When the client's answer to a request for information is due, while one is outstanding.</summary>
    public DateTimeOffset? ClientInfoDueAt { get; private set; }

    /// <summary>When the dispute must be resolved. Shown to the client as the expected resolution date.</summary>
    public DateTimeOffset SlaDueAt { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public DateTimeOffset? ClosedAt { get; private set; }

    /// <summary>Incremented on every change; used for optimistic concurrency.</summary>
    public int Version { get; private set; }

    /// <summary>
    /// How many events the timeline holds; the next event gets the next number. Kept on the dispute, so numbering does
    /// not depend on the timeline being loaded, and protected by the version check like every other change.
    /// </summary>
    public int TimelineLength { get; private set; }

    /// <summary>
    /// The Idempotency-Key the client sent when lodging, if any (see <see cref="SubmissionKey"/>). Unique per client.
    /// Only <see cref="Submit"/> sets it, so it cannot be added or replaced after lodging.
    /// </summary>
    public string? IdempotencyKey { get; private set; }

    /// <summary>
    /// SHA-256 of the lodging request that came with <see cref="IdempotencyKey"/>, so a retry can be told apart from a
    /// different request that reuses the key. Kept separately because the dispute itself changes after lodging.
    /// </summary>
    public string? RequestFingerprint { get; private set; }

    /// <summary>The timeline, oldest first. Includes events loaded from storage and any added since.</summary>
    public IReadOnlyList<DisputeEvent> Events => _events;

    /// <summary>The client's supporting documents, in the order they were added.</summary>
    public IReadOnlyList<EvidenceFile> Evidence => _evidence;

    /// <summary>
    /// Lodges a new dispute, online by the client or by a consultant for them. The transaction must pass every
    /// eligibility rule except "one open dispute per transaction", which the application checks for a friendly message
    /// and the database enforces against races.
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
        DateTimeOffset now,
        ClientContact? contact = null,
        SubmissionKey? submissionKey = null)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentException.ThrowIfNullOrWhiteSpace(reference);

        var violations = policy.CheckEligibility(transaction, now, requestedAmount: amount).ToList();
        if (!policy.RuleFor(reason).Channels.Contains(transaction.Channel))
        {
            violations.Add(new(DisputePolicy.ReasonNotAllowed,
                "That reason doesn't apply to this kind of payment. Please choose one of the reasons listed."));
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
            Description = RequireText(description, MaxDescriptionLength, "your description"),
            DisputedAmount = amount,
            Status = DisputeStatus.Submitted,
            SlaDueAt = policy.ResolutionDueAt(reason, now),
            CreatedAt = now,
            UpdatedAt = now,
            IdempotencyKey = submissionKey?.Key,
            RequestFingerprint = submissionKey?.RequestFingerprint,
        };

        contact ??= ClientContact.Online;
        dispute.Record(DisputeEventTypes.Submitted, contact.ActorFor(customerId), contact.Channel, now, new()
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
        // Only unassigned cases can be claimed. A case waiting for the client still belongs to its agent.
        EnsureAllowedFrom(Status is DisputeStatus.Submitted or DisputeStatus.Appealed, DisputeStatus.InReview);

        // An appeal needs fresh eyes: not the agent who declined it, nor the supervisor who rejected the credit.
        if (Status == DisputeStatus.Appealed && (agentId == DeclinedByAgentId || agentId == ApprovalDecidedBy))
        {
            throw new DisputeRuleViolationException(new RuleViolation(
                "AppealNeedsDifferentAgent", "An appeal must be reviewed by someone who was not involved in the decision."));
        }

        TransitionTo(DisputeStatus.InReview, DisputeEventTypes.CaseClaimed, Actor.Agent(agentId), now);
        AssignedAgentId = agentId;
    }

    /// <summary>The assigned agent asks the client for more information. The client has a few business days to answer.</summary>
    public void RequestInformation(Guid agentId, string question, DisputePolicy policy, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(policy);
        EnsureAllowedFrom(Status == DisputeStatus.InReview, DisputeStatus.AwaitingClientInfo);
        EnsureAssignedTo(agentId);
        var text = RequireText(question, MaxNoteLength, "the question");
        var dueAt = policy.ClientInfoDueAt(now);

        TransitionTo(DisputeStatus.AwaitingClientInfo, DisputeEventTypes.InformationRequested, Actor.Agent(agentId), now,
            new() { ["question"] = text, ["dueAt"] = Format(dueAt) });
        ClientInfoDueAt = dueAt;
    }

    /// <summary>The client answers a request for information, and the case goes back to the agent.</summary>
    public void ProvideInformation(string answer, DateTimeOffset now, ClientContact? contact = null)
    {
        EnsureAllowedFrom(Status == DisputeStatus.AwaitingClientInfo, DisputeStatus.InReview);
        var text = RequireText(answer, MaxNoteLength, "your answer");
        contact ??= ClientContact.Online;
        TransitionTo(DisputeStatus.InReview, DisputeEventTypes.InformationProvided, contact.ActorFor(CustomerId), now,
            new() { ["answer"] = text }, contact.Channel);
        ClientInfoDueAt = null;
    }

    /// <summary>
    /// The client did not answer in time, so the dispute is declined, with an explanation and the right to appeal like
    /// any other decline. Run by the SLA sweeper.
    /// </summary>
    public void ExpireInformationRequest(DisputePolicy policy, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(policy);
        EnsureAllowedFrom(Status == DisputeStatus.AwaitingClientInfo, DisputeStatus.Declined);

        if (ClientInfoDueAt is not { } dueAt || now <= dueAt)
        {
            throw new DisputeRuleViolationException(new RuleViolation(
                "InformationNotOverdue", "The client still has time to answer the request for information."));
        }

        var explanation = new DeclineExplanation(ClientWording.UnansweredReasons, ClientWording.UnansweredConsidered);
        TransitionTo(DisputeStatus.Declined, DisputeEventTypes.InformationRequestExpired, Actor.System("sla-sweeper"), now,
            DeclineData(explanation, policy, now));
        MarkDeclined(AssignedAgentId, now);
    }

    /// <summary>The client withdraws the dispute. Only possible before a decision is made.</summary>
    public void Withdraw(DateTimeOffset now, ClientContact? contact = null)
    {
        // Once a decision has been made, the dispute ends in a final decision, not a withdrawal. Otherwise a client
        // could withdraw during the appeal and lodge again, for a new first decision and another appeal.
        if (DeclinedAt is not null && Status is DisputeStatus.Submitted or DisputeStatus.AwaitingClientInfo)
        {
            throw new DisputeRuleViolationException(new RuleViolation(
                "DecisionAlreadyMade",
                "We've already made a decision on this dispute and we're now reviewing your appeal, so it can't be "
                + "withdrawn at this stage. We'll let you know the outcome of your appeal."));
        }

        contact ??= ClientContact.Online;
        TransitionTo(DisputeStatus.Withdrawn, DisputeEventTypes.Withdrawn, contact.ActorFor(CustomerId), now,
            new() { ["nextSteps"] = ClientWording.Withdrawn }, contact.Channel);
        ClientInfoDueAt = null;
        End(DisputeOutcome.Withdrawn, now);
    }

    /// <summary>
    /// The assigned agent decides in the client's favour. A credit above the approval threshold needs a supervisor
    /// (maker-checker); otherwise the dispute is upheld straight away.
    /// </summary>
    public void Uphold(Guid agentId, DisputePolicy policy, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(policy);
        EnsureAllowedFrom(Status == DisputeStatus.InReview, DisputeStatus.Upheld);
        EnsureAssignedTo(agentId);

        if (DisputedAmount > policy.ApprovalThreshold)
        {
            TransitionTo(DisputeStatus.PendingApproval, DisputeEventTypes.CreditApprovalRequested, Actor.Agent(agentId), now,
                new() { ["amountMinor"] = DisputedAmount.Minor.ToString(CultureInfo.InvariantCulture) });
            ApprovalRequestedBy = agentId;
            ApprovalDecidedBy = null;
            return;
        }

        TransitionTo(DisputeStatus.Upheld, DisputeEventTypes.Upheld, Actor.Agent(agentId), now);
    }

    /// <summary>
    /// A supervisor approves a credit an agent asked for. Only possible while approval is pending, and the supervisor
    /// must not be the agent who asked (four eyes).
    /// </summary>
    public void ApproveCredit(Guid supervisorId, DateTimeOffset now)
    {
        EnsureAllowedFrom(Status == DisputeStatus.PendingApproval, DisputeStatus.Upheld);
        EnsureFourEyes(supervisorId);
        TransitionTo(DisputeStatus.Upheld, DisputeEventTypes.CreditApproved, Actor.Supervisor(supervisorId), now);
        ApprovalDecidedBy = supervisorId;
    }

    /// <summary>
    /// A supervisor rejects the credit, which declines the dispute. Same rules as approval, and the same explanation
    /// as any other decline.
    /// </summary>
    public void RejectCredit(Guid supervisorId, DeclineExplanation explanation, DisputePolicy policy, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(policy);
        EnsureAllowedFrom(Status == DisputeStatus.PendingApproval, DisputeStatus.Declined);
        EnsureFourEyes(supervisorId);
        var data = DeclineData(RequireExplanation(explanation), policy, now);
        TransitionTo(DisputeStatus.Declined, DisputeEventTypes.CreditRejected, Actor.Supervisor(supervisorId), now, data);
        ApprovalDecidedBy = supervisorId;
        MarkDeclined(AssignedAgentId, now);
    }

    /// <summary>
    /// The assigned agent declines the dispute. The client sees the reasons, what was considered, and what they can do
    /// next: appeal, or, once the decision is final, go to the ombud.
    /// </summary>
    public void Decline(Guid agentId, DeclineExplanation explanation, DisputePolicy policy, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(policy);

        // Not while waiting for the client: they were promised time to answer. The SLA sweeper declines it if they don't.
        EnsureAllowedFrom(Status == DisputeStatus.InReview, DisputeStatus.Declined);
        EnsureAssignedTo(agentId);
        var data = DeclineData(RequireExplanation(explanation), policy, now);
        TransitionTo(DisputeStatus.Declined, DisputeEventTypes.Declined, Actor.Agent(agentId), now, data);
        MarkDeclined(agentId, now);
    }

    /// <summary>
    /// The client appeals a decline within the appeal window. A new resolution date applies. There is one appeal per
    /// dispute: a second decline is the bank's final answer, and the client can take it to the National Financial Ombud.
    /// </summary>
    public void Appeal(string grounds, DisputePolicy policy, DateTimeOffset now, ClientContact? contact = null)
    {
        ArgumentNullException.ThrowIfNull(policy);
        EnsureAllowedFrom(Status == DisputeStatus.Declined, DisputeStatus.Appealed);

        if (AppealedAt is not null)
        {
            throw new DisputeRuleViolationException(new RuleViolation(
                "NoAppealsLeft",
                "You've already appealed this dispute, so this is our final decision. If you still disagree, "
                + $"the {policy.Options.Ombud.Name} can review it independently and free of charge."));
        }

        if (SouthAfricanCalendar.DateOf(now) > policy.LastDayToAppeal(RequireDeclinedAt()))
        {
            throw new DisputeRuleViolationException(new RuleViolation(
                "AppealWindowClosed", string.Create(CultureInfo.InvariantCulture,
                    $"We're sorry, the time to appeal has passed. An appeal needs to reach us within "
                    + $"{policy.Options.AppealWindowDays} days of our decision.")));
        }

        var text = RequireText(grounds, MaxNoteLength, "your reasons for appealing");
        var dueAt = policy.ResolutionDueAt(Reason, now);
        contact ??= ClientContact.Online;
        TransitionTo(DisputeStatus.Appealed, DisputeEventTypes.Appealed, contact.ActorFor(CustomerId), now,
            new() { ["grounds"] = text, ["slaDueAt"] = Format(dueAt) }, contact.Channel);
        AssignedAgentId = null;
        AppealedAt = now;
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
            new() { ["outcome"] = outcome.ToString(), ["nextSteps"] = ClientWording.Refunded });
        End(outcome, now);
    }

    /// <summary>
    /// Closes a declined dispute once it can no longer be appealed: straight away if the appeal has been used,
    /// otherwise after the last day to appeal. The decline is now final, so the client is given the ombud's details.
    /// Run by the SLA sweeper.
    /// </summary>
    public void CloseAfterAppealWindow(DisputePolicy policy, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(policy);
        EnsureAllowedFrom(Status == DisputeStatus.Declined, DisputeStatus.Closed);

        if (AppealedAt is null && SouthAfricanCalendar.DateOf(now) <= policy.LastDayToAppeal(RequireDeclinedAt()))
        {
            throw new DisputeRuleViolationException(new RuleViolation(
                "AppealWindowOpen", "The client can still appeal this dispute."));
        }

        TransitionTo(DisputeStatus.Closed, DisputeEventTypes.Closed, Actor.System("sla-sweeper"), now,
            new() { ["outcome"] = nameof(DisputeOutcome.Declined), ["nextSteps"] = ClientWording.ClosedAfterFinalDecision(policy.Options.Ombud) });
        End(DisputeOutcome.Declined, now);
    }

    /// <summary>
    /// The assigned agent moves the resolution date the client was promised, for example while a merchant or card
    /// scheme responds. The client sees the new date and the reason, and a date can only move so far past the one first
    /// promised. An earlier date is allowed: it is good news.
    /// </summary>
    public void ChangeResolutionDate(Guid agentId, DateTimeOffset newDueAt, string reason, DisputePolicy policy, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(policy);
        EnsureActionAllowed(Status is DisputeStatus.InReview or DisputeStatus.AwaitingClientInfo, "Moving the resolution date");
        EnsureAssignedTo(agentId);
        var text = RequireText(reason, MaxNoteLength, "the reason for the new date");
        var dueAt = policy.Calendar.NextBusinessDayIfClosed(newDueAt);

        if (dueAt <= now)
        {
            throw new DisputeRuleViolationException(new RuleViolation(
                "ResolutionDateInPast", "The new resolution date must be in the future."));
        }

        if (dueAt == SlaDueAt)
        {
            throw new DisputeRuleViolationException(new RuleViolation(
                "ResolutionDateUnchanged", "That is already the resolution date."));
        }

        if (dueAt > policy.LatestResolutionDate(Reason, AppealedAt ?? CreatedAt))
        {
            throw new DisputeRuleViolationException(new RuleViolation("ResolutionDateTooLate", string.Create(
                CultureInfo.InvariantCulture,
                $"A resolution date can move at most {policy.Options.MaxResolutionDateMoveDays} days past the date first promised.")));
        }

        RecordChange(DisputeEventTypes.ResolutionDateChanged, Actor.Agent(agentId), now, new()
        {
            ["previousDueAt"] = Format(SlaDueAt),
            ["slaDueAt"] = Format(dueAt),
            ["changeReason"] = text,
        });
        SlaDueAt = dueAt;
    }

    /// <summary>
    /// The client tells us they can't cover essentials without this money, so the case moves up the agent queue. Only
    /// the fact and the time are recorded. Declaring it again changes nothing.
    /// </summary>
    public void DeclareHardship(DateTimeOffset now, ClientContact? contact = null)
    {
        EnsureActionAllowed(!DisputeTransitions.InactiveStatuses.Contains(Status), "Declaring hardship");

        if (HardshipDeclaredAt is not null)
        {
            return;
        }

        contact ??= ClientContact.Online;
        RecordChange(DisputeEventTypes.HardshipDeclared, contact.ActorFor(CustomerId), now,
            new() { ["priority"] = nameof(DisputePriority.High) }, contact.Channel);
        HardshipDeclaredAt = now;
        Priority = DisputePriority.High;
    }

    /// <summary>
    /// Records what the system's checks of the client's transactions found (see <see cref="AutomaticChecks"/>), once,
    /// at lodging, before anyone has picked the dispute up. It is evidence for the consultant and an update for the
    /// client; it changes nothing else about the dispute.
    /// </summary>
    public void RecordAutomaticChecks(string findings, DateTimeOffset now)
    {
        EnsureActionAllowed(Status == DisputeStatus.Submitted, "Recording the automatic checks");
        ArgumentException.ThrowIfNullOrWhiteSpace(findings);

        if (_events.Any(e => e.Type == DisputeEventTypes.AutomaticChecksCompleted))
        {
            throw new InvalidOperationException("The automatic checks have already been recorded for this dispute.");
        }

        RecordChange(DisputeEventTypes.AutomaticChecksCompleted, Actor.System("automatic-checks"), now,
            new() { ["checks"] = findings });
    }

    /// <summary>
    /// Throws unless the client may add a document now: the dispute is still active and has room for another. Checked
    /// again by <see cref="AddEvidence"/>; on its own it lets a document be turned away before its bytes are read.
    /// </summary>
    public void EnsureCanAddEvidence()
    {
        EnsureActionAllowed(!DisputeTransitions.InactiveStatuses.Contains(Status), "Adding a document");
        if (_evidence.Count >= EvidenceRules.MaxFilesPerDispute)
        {
            throw new DisputeRuleViolationException(new RuleViolation(
                "TooManyDocuments",
                $"A dispute can hold up to {EvidenceRules.MaxFilesPerDispute} documents, and this one has them all. If you "
                + "need to share more, a consultant can ask you for it."));
        }
    }

    /// <summary>
    /// The client adds a supporting document while the dispute is open, a declined one included, since the document
    /// may be what an appeal rests on. At most <see cref="EvidenceRules.MaxFilesPerDispute"/>; the application has
    /// already checked the file's real type, scanned it and stored it nowhere yet. Returns the record of the document,
    /// whose <see cref="EvidenceFile.ObjectKey"/> says where to store it.
    /// </summary>
    public EvidenceFile AddEvidence(EvidenceUpload upload, DateTimeOffset now, ClientContact? contact = null)
    {
        ArgumentNullException.ThrowIfNull(upload);
        EnsureCanAddEvidence();

        if (upload.Sha256 is not { Length: 64 } || !upload.Sha256.All(char.IsAsciiHexDigitLower))
        {
            throw new ArgumentException("A document needs its SHA-256 as 64 lower-case hex characters.", nameof(upload));
        }

        if (EvidenceRules.Problem(upload) is { } problem)
        {
            throw new DisputeRuleViolationException(problem);
        }

        var file = new EvidenceFile(Guid.CreateVersion7(now), Id, upload, EvidenceRules.DisplayName(upload.FileName, upload.ContentType), now);
        contact ??= ClientContact.Online;
        RecordChange(DisputeEventTypes.EvidenceAdded, contact.ActorFor(CustomerId), now, new()
        {
            ["evidenceId"] = file.Id.ToString(),
            ["fileName"] = file.FileName,
            ["contentType"] = file.ContentType,
            ["sizeBytes"] = file.SizeBytes.ToString(CultureInfo.InvariantCulture),
        }, contact.Channel);
        _evidence.Add(file);
        return file;
    }

    /// <summary>
    /// The client withdraws their consent to the hardship flag. The flag is cleared and the dispute goes back to its
    /// normal place in the queue; the timeline keeps the fact that it was declared and removed.
    /// </summary>
    public void RemoveHardship(DateTimeOffset now, ClientContact? contact = null)
    {
        EnsureActionAllowed(!DisputeTransitions.InactiveStatuses.Contains(Status), "Removing the hardship flag");

        if (HardshipDeclaredAt is null)
        {
            throw new DisputeRuleViolationException(new RuleViolation(
                "NoHardshipDeclared", "This dispute isn't marked as urgent."));
        }

        contact ??= ClientContact.Online;
        RecordChange(DisputeEventTypes.HardshipRemoved, contact.ActorFor(CustomerId), now,
            new() { ["priority"] = nameof(DisputePriority.Standard) }, contact.Channel);
        HardshipDeclaredAt = null;
        Priority = DisputePriority.Standard;
    }

    /// <summary>The single place where the status changes: checks the state machine, then records the event.</summary>
    private void TransitionTo(
        DisputeStatus target,
        string eventType,
        Actor actor,
        DateTimeOffset now,
        Dictionary<string, string>? data = null,
        ContactChannel? channel = null)
    {
        if (!DisputeTransitions.IsAllowed(Status, target))
        {
            throw new InvalidDisputeTransitionException(Status, target);
        }

        var from = Status;
        Status = target;

        data ??= [];
        data["from"] = from.ToString();
        data["to"] = target.ToString();
        RecordChange(eventType, actor, now, data, channel);
    }

    /// <summary>Records a change that is not a status change, such as a new resolution date, and bumps the version.</summary>
    private void RecordChange(
        string eventType,
        Actor actor,
        DateTimeOffset now,
        Dictionary<string, string> data,
        ContactChannel? channel = null)
    {
        UpdatedAt = now;
        Version++;
        Record(eventType, actor, channel ?? DefaultChannel(actor), now, data);
    }

    private void Record(string eventType, Actor actor, ContactChannel channel, DateTimeOffset now, Dictionary<string, string> data) =>
        _events.Add(new DisputeEvent(Id, ++TimelineLength, eventType, actor, channel, now, data));

    /// <summary>
    /// The channel for staff and processes: staff act in the workbench, processes automatically. Actions a client asks
    /// for always say how they reached us, through <see cref="ClientContact"/>.
    /// </summary>
    private static ContactChannel DefaultChannel(Actor actor) =>
        actor.Type == ActorType.System ? ContactChannel.Automated : ContactChannel.Workbench;

    /// <summary>
    /// The timeline data for any decline: the reasons, what was considered, and what the client can do next. A decline
    /// after an appeal is final, so it points to the ombud instead of offering another appeal.
    /// </summary>
    private Dictionary<string, string> DeclineData(DeclineExplanation explanation, DisputePolicy policy, DateTimeOffset now) => new()
    {
        ["explanation"] = explanation.Reasons,
        ["considered"] = explanation.Considered,
        ["nextSteps"] = AppealedAt is null
            ? ClientWording.AppealPossible(policy.LastDayToAppeal(now))
            : ClientWording.FinalDecision(policy.Options.Ombud),
    };

    private DateTimeOffset RequireDeclinedAt() =>
        DeclinedAt ?? throw new InvalidOperationException("A declined dispute must record when it was declined.");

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

    /// <summary>
    /// Rejects an action that does not apply to the current status, before any other rule is checked. The transition
    /// table alone is not enough: "upheld" may follow "in review", but only through the agent's decision, never through
    /// a supervisor approving a credit nobody asked for.
    /// </summary>
    private void EnsureAllowedFrom(bool currentStatusAllowsIt, DisputeStatus target)
    {
        if (!currentStatusAllowsIt)
        {
            throw new InvalidDisputeTransitionException(Status, target);
        }
    }

    /// <summary>The same guard for actions that do not change the status, such as moving the resolution date.</summary>
    private void EnsureActionAllowed(bool currentStatusAllowsIt, string action)
    {
        if (!currentStatusAllowsIt)
        {
            throw new InvalidDisputeTransitionException(Status, action);
        }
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
        if (supervisorId == ApprovalRequestedBy || supervisorId == AssignedAgentId)
        {
            throw new DisputeRuleViolationException(new RuleViolation(
                "FourEyesRequired", "A credit must be approved by someone other than the agent who requested it."));
        }
    }

    private static DeclineExplanation RequireExplanation(DeclineExplanation explanation)
    {
        ArgumentNullException.ThrowIfNull(explanation);
        return new(
            RequireText(explanation.Reasons, MaxNoteLength, "the reasons"),
            RequireText(explanation.Considered, MaxNoteLength, "what was considered"));
    }

    /// <param name="what">The field in plain words, as the person typing it would name it, for example "your answer".</param>
    private static string RequireText(string? text, int maxLength, string what)
    {
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            throw new DisputeRuleViolationException(new RuleViolation("TextRequired", "Please add a few words so we can understand."));
        }

        if (trimmed.Length > maxLength)
        {
            throw new DisputeRuleViolationException(new RuleViolation("TextTooLong", string.Create(
                CultureInfo.InvariantCulture, $"Please keep {what} to {maxLength} characters or fewer.")));
        }

        if (HasHiddenCharacters(trimmed))
        {
            throw new DisputeRuleViolationException(new RuleViolation(
                "TextHasControlCharacters", "Please remove any special or hidden characters from the text."));
        }

        return trimmed;
    }

    /// <summary>
    /// Text a person cannot see but software reads: control characters other than tab and line breaks; the marks that
    /// reverse or isolate the direction of text; zero-width characters and the byte order mark; and half of a
    /// surrogate pair, which is not valid Unicode. PostgreSQL cannot store NUL in JSON, direction marks can make a note
    /// read differently on an agent's screen from what the client typed, and invisible characters can hide words from
    /// a search or make two references look the same.
    /// </summary>
    private static bool HasHiddenCharacters(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
                continue;
            }

            if (char.IsSurrogate(c) || IsHiddenCharacter(c))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsHiddenCharacter(char c) =>
        (char.IsControl(c) && c is not ('\t' or '\r' or '\n'))
        || c is (char)0x200B or (char)0x200E or (char)0x200F // zero-width space, left-to-right and right-to-left marks
        // U+200C and U+200D (the zero-width joiners) are allowed: emoji and some scripts need them.
        || c is >= (char)0x202A and <= (char)0x202E   // direction embeddings and overrides
        || c is >= (char)0x2060 and <= (char)0x2064   // word joiner and invisible operators
        || c is >= (char)0x2066 and <= (char)0x2069   // direction isolates
        || c is (char)0x061C or (char)0xFEFF;         // Arabic letter mark, byte order mark

    private static string Format(DateTimeOffset moment) => moment.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
}
