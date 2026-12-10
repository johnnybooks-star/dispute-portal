using System.Globalization;

namespace DisputePortal.Disputes.Domain;

/// <summary>
/// Business settings for disputes. These are configuration, so the business can change a window or threshold without
/// a code change; changes to them are audited.
/// </summary>
public sealed class DisputePolicyOptions
{
    /// <summary>How old a transaction may be and still be disputed online.</summary>
    public int DisputeWindowDays { get; init; } = 120;

    /// <summary>How long after a decline the client may appeal.</summary>
    public int AppealWindowDays { get; init; } = 30;

    /// <summary>Business days the client has to answer a request for information before the dispute is declined.</summary>
    public int ClientInfoResponseBusinessDays { get; init; } = 5;

    /// <summary>Provisional credits above this amount need a supervisor's approval (maker-checker).</summary>
    public long ApprovalThresholdCents { get; init; } = 500_000;

    /// <summary>Public holidays declared at short notice, such as election days.</summary>
    public IReadOnlyList<DateOnly> AdditionalPublicHolidays { get; init; } = [];

    public IReadOnlyDictionary<DisputeReason, ReasonRule> Reasons { get; init; } = DefaultReasons;

    /// <summary>The reason rules agreed with the business. See docs/adr/0004-persistence-and-audit.md for context.</summary>
    public static IReadOnlyDictionary<DisputeReason, ReasonRule> DefaultReasons { get; } =
        new Dictionary<DisputeReason, ReasonRule>
        {
            [DisputeReason.UnauthorisedOrFraud] = new(
                new HashSet<TransactionChannel> { TransactionChannel.Card, TransactionChannel.Eft, TransactionChannel.DebitOrder },
                ResolutionDays: 30, ChargebackEligible: true, ProvisionalCredit.Full),
            [DisputeReason.DuplicateCharge] = new(
                new HashSet<TransactionChannel> { TransactionChannel.Card },
                ResolutionDays: 30, ChargebackEligible: true, ProvisionalCredit.Full),
            [DisputeReason.IncorrectAmount] = new(
                new HashSet<TransactionChannel> { TransactionChannel.Card },
                ResolutionDays: 30, ChargebackEligible: true, ProvisionalCredit.Difference),
            [DisputeReason.GoodsOrServicesNotReceived] = new(
                new HashSet<TransactionChannel> { TransactionChannel.Card },
                ResolutionDays: 45, ChargebackEligible: true, ProvisionalCredit.None),
            [DisputeReason.CancelledRecurringStillCharged] = new(
                new HashSet<TransactionChannel> { TransactionChannel.Card, TransactionChannel.DebitOrder },
                ResolutionDays: 30, ChargebackEligible: true, ProvisionalCredit.Full),
            [DisputeReason.CashNotDispensed] = new(
                new HashSet<TransactionChannel> { TransactionChannel.Atm },
                ResolutionDays: 10, ChargebackEligible: false, ProvisionalCredit.Full),
        };
}

/// <summary>
/// The dispute rules: whether a transaction can be disputed, which reasons apply, and when things are due.
/// Every message is written for the client and is shown in the app as it is.
/// </summary>
public sealed class DisputePolicy(DisputePolicyOptions options)
{
    public const string TransactionPending = "TransactionPending";
    public const string OutsideDisputeWindow = "OutsideDisputeWindow";
    public const string NotADisputableDebit = "NotADisputableDebit";
    public const string OpenDisputeExists = "OpenDisputeExists";
    public const string AmountNotPositive = "AmountNotPositive";
    public const string AmountExceedsTransaction = "AmountExceedsTransaction";
    public const string ReasonNotAllowed = "ReasonNotAllowed";

    public DisputePolicyOptions Options { get; } = options;

    public SouthAfricanCalendar Calendar { get; } = new(options.AdditionalPublicHolidays);

    public Money ApprovalThreshold => Money.Zar(Options.ApprovalThresholdCents);

    /// <summary>
    /// Checks whether a transaction can be disputed. Returns every rule that fails, so the client sees all the reasons
    /// at once rather than fixing them one by one.
    /// </summary>
    /// <param name="transaction">The transaction to check.</param>
    /// <param name="now">The current time.</param>
    /// <param name="openDisputeReference">Reference of an open dispute on the same transaction, if there is one.</param>
    /// <param name="requestedAmount">The amount the client wants to dispute, when known.</param>
    public IReadOnlyList<RuleViolation> CheckEligibility(
        TransactionSnapshot transaction,
        DateTimeOffset now,
        string? openDisputeReference = null,
        Money? requestedAmount = null)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        var violations = new List<RuleViolation>();

        if (transaction.Status == TransactionStatus.Pending)
        {
            violations.Add(new(TransactionPending,
                "This transaction hasn't cleared yet. You can dispute it once it shows as posted."));
        }

        if (now - transaction.OccurredAt > TimeSpan.FromDays(Options.DisputeWindowDays))
        {
            violations.Add(new(OutsideDisputeWindow, string.Create(CultureInfo.InvariantCulture,
                $"Transactions older than {Options.DisputeWindowDays} days can't be disputed online. Please call us.")));
        }

        if (transaction.Direction == TransactionDirection.Credit || transaction.Channel == TransactionChannel.InternalTransfer)
        {
            violations.Add(new(NotADisputableDebit, "Money you moved between your own accounts or received can't be disputed."));
        }

        if (openDisputeReference is not null)
        {
            violations.Add(new(OpenDisputeExists,
                $"You already have an open dispute for this transaction ({openDisputeReference})."));
        }

        if (requestedAmount is { } amount)
        {
            if (!amount.IsPositive)
            {
                violations.Add(new(AmountNotPositive, "The amount must be more than zero."));
            }
            else if (amount.Currency != transaction.Amount.Currency || amount > transaction.Amount)
            {
                violations.Add(new(AmountExceedsTransaction, "The amount can't be more than the transaction amount."));
            }
        }

        return violations;
    }

    /// <summary>The reasons a client can choose for a transaction from this channel.</summary>
    public IReadOnlyList<DisputeReason> ReasonsFor(TransactionChannel channel) =>
        [.. Options.Reasons.Where(r => r.Value.Channels.Contains(channel)).Select(r => r.Key)];

    public ReasonRule RuleFor(DisputeReason reason) => Options.Reasons[reason];

    /// <summary>When a dispute submitted (or appealed) now must be resolved. Never falls on a weekend or public holiday.</summary>
    public DateTimeOffset ResolutionDueAt(DisputeReason reason, DateTimeOffset now) =>
        Calendar.NextBusinessDayIfClosed(now.AddDays(RuleFor(reason).ResolutionDays));

    /// <summary>When the client's answer to a request for information is due.</summary>
    public DateTimeOffset ClientInfoDueAt(DateTimeOffset now) =>
        Calendar.AddBusinessDays(now, Options.ClientInfoResponseBusinessDays);

    /// <summary>The last moment a declined dispute can be appealed.</summary>
    public DateTimeOffset AppealDeadline(DateTimeOffset declinedAt) => declinedAt.AddDays(Options.AppealWindowDays);
}
