using System.Globalization;

namespace DisputePortal.Disputes.Domain;

/// <summary>
/// Business settings for disputes. These are configuration, so the business can change a window or threshold without
/// a code change; changes to them are audited.
/// </summary>
public sealed class DisputePolicyOptions
{
    /// <summary>
    /// How many calendar days after a transaction it can still be disputed online, per channel. The count starts the
    /// day after the transaction, by South African date, and includes the last day. A channel missing from this list
    /// cannot be disputed online.
    /// </summary>
    public IReadOnlyDictionary<TransactionChannel, int> DisputeWindowDays { get; init; } = DefaultDisputeWindowDays;

    /// <summary>The only currency disputes are handled in online. Other currencies go to the call centre.</summary>
    public string Currency { get; init; } = Money.Rand;

    /// <summary>
    /// How long after a decline the client may appeal, in South African calendar days. The last day counts in full, so
    /// the date quoted to the client is the date the rule applies.
    /// </summary>
    public int AppealWindowDays { get; init; } = 30;

    /// <summary>
    /// The most an agent can move a resolution date past the one first promised (or promised on appeal). Every move
    /// needs a reason the client sees; this stops a case drifting from one new date to the next.
    /// </summary>
    public int MaxResolutionDateMoveDays { get; init; } = 30;

    /// <summary>The independent ombud quoted on every final decision. The details must match the client terms.</summary>
    public OmbudContact Ombud { get; init; } = new("National Financial Ombud Scheme", "https://nfosa.co.za", "0860 800 900");

    /// <summary>
    /// The number every "please call us" message gives, so a client who can't dispute online knows where to turn.
    /// The default is a fictional demo number; each environment sets the real contact centre number.
    /// </summary>
    public string ContactPhone { get; init; } = "0860 000 000";

    /// <summary>Business days the client has to answer a request for information before the dispute is declined.</summary>
    public int ClientInfoResponseBusinessDays { get; init; } = 5;

    /// <summary>Provisional credits above this amount need a supervisor's approval (maker-checker).</summary>
    public long ApprovalThresholdCents { get; init; } = 500_000;

    /// <summary>Public holidays declared at short notice, such as election days.</summary>
    public IReadOnlyList<DateOnly> AdditionalPublicHolidays { get; init; } = [];

    public IReadOnlyDictionary<DisputeReason, ReasonRule> Reasons { get; init; } = DefaultReasons;

    /// <summary>
    /// Card schemes allow about 120 days for most chargebacks. Debit orders follow the payment system's rule in force
    /// since 13 April 2026: at most 60 calendar days, counted from the day after the debit.
    /// </summary>
    public static IReadOnlyDictionary<TransactionChannel, int> DefaultDisputeWindowDays { get; } =
        new Dictionary<TransactionChannel, int>
        {
            [TransactionChannel.Card] = 120,
            [TransactionChannel.Eft] = 120,
            [TransactionChannel.Atm] = 120,
            [TransactionChannel.DebitOrder] = 60,
        };

    /// <summary>The reason rules agreed with the business. See docs/adr/0004-dispute-rules-and-persistence.md.</summary>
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
            [DisputeReason.AuthorisedPaymentScam] = new(
                new HashSet<TransactionChannel> { TransactionChannel.Eft },
                ResolutionDays: 10, ChargebackEligible: false, ProvisionalCredit.None),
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
    public const string CurrencyNotSupported = "CurrencyNotSupported";

    public DisputePolicyOptions Options { get; } = Validated(options);

    public SouthAfricanCalendar Calendar { get; } = new(options.AdditionalPublicHolidays);

    public Money ApprovalThreshold => new(Options.ApprovalThresholdCents, Options.Currency);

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
                "This transaction hasn't cleared yet. You'll be able to dispute it once it shows as posted."));
        }

        var isDisputableDebit = transaction.Direction == TransactionDirection.Debit
            && transaction.Channel != TransactionChannel.InternalTransfer;

        if (!isDisputableDebit)
        {
            violations.Add(new(NotADisputableDebit,
                "Money you received, or moved between your own accounts, can't be disputed. If something looks wrong, "
                + $"please call us on {Options.ContactPhone} and we'll help."));
        }
        else if (SouthAfricanCalendar.DateOf(now) > DisputeDeadline(transaction))
        {
            violations.Add(new(OutsideDisputeWindow, OutsideWindowMessage(transaction.Channel)));
        }

        if (transaction.Amount.Currency != Options.Currency)
        {
            violations.Add(new(CurrencyNotSupported, $"We can only take disputes online for payments in rand. Please call us on {Options.ContactPhone} and we'll gladly help."));
        }

        if (openDisputeReference is not null)
        {
            violations.Add(new(OpenDisputeExists,
                $"You've already disputed this transaction ({openDisputeReference}), and we're working on it."));
        }

        if (requestedAmount is { } amount)
        {
            if (!amount.IsPositive)
            {
                violations.Add(new(AmountNotPositive, "Please enter an amount of more than R0."));
            }
            else if (amount.Currency != transaction.Amount.Currency || amount > transaction.Amount)
            {
                violations.Add(new(AmountExceedsTransaction, "Please enter an amount that isn't more than the payment itself."));
            }
        }

        return violations;
    }

    /// <summary>
    /// The last South African date on which the transaction can be disputed online. Shown to the client before they
    /// start, so the app never promises a dispute the rules would refuse.
    /// </summary>
    public DateOnly DisputeDeadline(TransactionSnapshot transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);

        // Fail safe: a channel nobody configured a window for gets none, rather than an unlimited one.
        var windowDays = Options.DisputeWindowDays.GetValueOrDefault(transaction.Channel, -1);
        return SouthAfricanCalendar.DateOf(transaction.OccurredAt).AddDays(windowDays);
    }

    /// <summary>The reasons a client can choose for a transaction from this channel.</summary>
    public IReadOnlyList<DisputeReason> ReasonsFor(TransactionChannel channel) =>
        [.. Options.Reasons.Where(r => r.Value.Channels.Contains(channel)).Select(r => r.Key)];

    public ReasonRule RuleFor(DisputeReason reason) =>
        Options.Reasons.TryGetValue(reason, out var rule)
            ? rule
            : throw new ArgumentOutOfRangeException(nameof(reason), reason, "Not a dispute reason.");

    /// <summary>
    /// Refuses settings that would break a promise to clients: every reason needs a rule, and every number must be
    /// positive. Better the service fails to start than answers a client wrongly.
    /// </summary>
    private static DisputePolicyOptions Validated(DisputePolicyOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var problems = new List<string>();

        problems.AddRange(Enum.GetValues<DisputeReason>()
            .Where(reason => !options.Reasons.ContainsKey(reason))
            .Select(reason => $"Reasons has no rule for {reason}."));
        problems.AddRange(options.Reasons
            .Where(r => r.Value.ResolutionDays <= 0 || r.Value.Channels.Count == 0)
            .Select(r => $"Reasons[{r.Key}] needs a positive ResolutionDays and at least one channel."));
        problems.AddRange(options.DisputeWindowDays
            .Where(w => w.Value <= 0)
            .Select(w => $"DisputeWindowDays[{w.Key}] must be positive; leave a channel out to stop online disputes."));

        if (options.AppealWindowDays <= 0) problems.Add("AppealWindowDays must be positive.");
        if (options.MaxResolutionDateMoveDays < 0) problems.Add("MaxResolutionDateMoveDays can't be negative.");
        if (options.ClientInfoResponseBusinessDays <= 0) problems.Add("ClientInfoResponseBusinessDays must be positive.");
        if (options.ApprovalThresholdCents <= 0) problems.Add("ApprovalThresholdCents must be positive.");

        return problems.Count == 0
            ? options
            : throw new ArgumentException("Invalid dispute policy settings: " + string.Join(" ", problems), nameof(options));
    }

    /// <summary>When a dispute submitted (or appealed) now must be resolved. Never falls on a weekend or public holiday.</summary>
    public DateTimeOffset ResolutionDueAt(DisputeReason reason, DateTimeOffset now) =>
        Calendar.NextBusinessDayIfClosed(now.AddDays(RuleFor(reason).ResolutionDays));

    /// <summary>When the client's answer to a request for information is due.</summary>
    public DateTimeOffset ClientInfoDueAt(DateTimeOffset now) =>
        Calendar.AddBusinessDays(now, Options.ClientInfoResponseBusinessDays);

    /// <summary>
    /// The latest a resolution date may move to, for a dispute whose current round (lodging or appeal) started at
    /// <paramref name="roundStartedAt"/>.
    /// </summary>
    public DateTimeOffset LatestResolutionDate(DisputeReason reason, DateTimeOffset roundStartedAt) =>
        Calendar.NextBusinessDayIfClosed(ResolutionDueAt(reason, roundStartedAt).AddDays(Options.MaxResolutionDateMoveDays));

    /// <summary>The last South African date on which a declined dispute can be appealed. The whole day counts.</summary>
    public DateOnly LastDayToAppeal(DateTimeOffset declinedAt) =>
        SouthAfricanCalendar.DateOf(declinedAt).AddDays(Options.AppealWindowDays);

    private string OutsideWindowMessage(TransactionChannel channel)
    {
        var olderDebitOrders =
            $"For an older debit order, please call us on {Options.ContactPhone}, or ask the company that collected it for a refund.";

        if (!Options.DisputeWindowDays.TryGetValue(channel, out var days))
        {
            return $"This kind of payment can't be disputed online, but we'd be glad to help if you call us on {Options.ContactPhone}.";
        }

        return channel == TransactionChannel.DebitOrder
            ? string.Create(CultureInfo.InvariantCulture,
                $"Debit orders can be disputed online for up to {days} days. {olderDebitOrders}")
            : string.Create(CultureInfo.InvariantCulture,
                $"This payment is more than {days} days old, so it can't be disputed online. Please call us on {Options.ContactPhone} and we'll help.");
    }
}
