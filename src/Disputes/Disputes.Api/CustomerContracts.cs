using System.Globalization;
using System.Text.Json.Serialization;
using DisputePortal.Disputes.Application;
using DisputePortal.Disputes.Domain;

namespace DisputePortal.Disputes.Api;

// Request and response bodies for the client's endpoints. Every text a client reads comes from ClientWording in the
// domain, so the app, notifications and the terms use the same words. Staff identifiers are never sent to clients.

/// <summary>Body of <c>POST /api/v1/disputes</c>.</summary>
internal sealed record SubmitDisputeRequest(
    string TransactionId,
    [property: JsonConverter(typeof(ReasonNameConverter))] DisputeReason Reason,
    string Description,
    long? AmountMinor,
    bool Hardship);

/// <summary>
/// Reasons are accepted by name only. The default converter would also take a number, and a number that is not a
/// reason would reach the rules as an unknown value.
/// </summary>
internal sealed class ReasonNameConverter() : JsonStringEnumConverter<DisputeReason>(namingPolicy: null, allowIntegerValues: false);

/// <summary>Body of <c>POST /api/v1/disputes/reason-check</c>: the choices on the form, before lodging.</summary>
internal sealed record ReasonCheckRequest(
    string TransactionId,
    [property: JsonConverter(typeof(ReasonNameConverter))] DisputeReason Reason,
    string? Description);

/// <summary>A reason that seems to fit the client's words better, or null when their choice fits.</summary>
internal sealed record ReasonCheckResponse(ReasonSuggestionResponse? Suggestion);

/// <summary>The suggested reason's code and label, and the message to show the client.</summary>
internal sealed record ReasonSuggestionResponse(string Code, string Label, string Message)
{
    public static ReasonSuggestionResponse From(ReasonSuggestion suggestion) =>
        new(suggestion.Reason.ToString(), ClientWording.ReasonLabel(suggestion.Reason), suggestion.Message);
}

/// <summary>Body for an answer to a question or the grounds of an appeal.</summary>
internal sealed record TextRequest(string Text);

/// <summary>Body of <c>PUT /api/v1/disputes/{id}/hardship</c>.</summary>
internal sealed record HardshipRequest(bool Hardship);

internal sealed record ProfileResponse(string FirstName);

/// <summary>A reason as offered to the client: a stable code for the request, and the words to show.</summary>
internal sealed record ReasonOption(string Code, string Label)
{
    public static ReasonOption From(DisputeReason reason) => new(reason.ToString(), ClientWording.ReasonLabel(reason));
}

internal sealed record BlockerResponse(string Code, string Message);

internal sealed record OpenDisputeResponse(Guid Id, string Reference);

internal sealed record TransactionResponse(
    string Id,
    string AccountId,
    DateTimeOffset OccurredAt,
    string Description,
    long AmountMinor,
    string Currency,
    string Direction,
    string Channel,
    string Status,
    string? CardLast4,
    bool CanDispute,
    DateOnly? DisputeBy,
    IReadOnlyList<ReasonOption> Reasons,
    IReadOnlyList<BlockerResponse> Blockers,
    OpenDisputeResponse? OpenDispute)
{
    public static TransactionResponse From(TransactionView view)
    {
        var t = view.Transaction;
        return new(
            t.TransactionId,
            t.AccountId,
            t.OccurredAt,
            t.MerchantName,
            t.Amount.Minor,
            t.Amount.Currency,
            t.Direction.ToString(),
            t.Channel.ToString(),
            t.Status.ToString(),
            t.CardLast4,
            view.CanDispute,
            view.DisputeBy,
            [.. view.Reasons.Select(ReasonOption.From)],
            [.. view.Blockers.Select(b => new BlockerResponse(b.Code, b.Message))],
            view.OpenDispute is { } open ? new OpenDisputeResponse(open.DisputeId, open.Reference) : null);
    }
}

internal sealed record DisputeSummaryResponse(
    Guid Id,
    string Reference,
    string TransactionId,
    string Merchant,
    DateTimeOffset TransactionDate,
    long AmountMinor,
    string Currency,
    string Reason,
    string ReasonLabel,
    string Status,
    string StatusLabel,
    string? Outcome,
    bool Urgent,
    DateTimeOffset ResolutionDueAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ClosedAt,
    long TransactionAmountMinor)
{
    /// <summary>
    /// The status code a client sees. Waiting for a supervisor's approval is an internal step, so it is reported as
    /// being reviewed, like its label.
    /// </summary>
    private static string ClientStatus(DisputeStatus status) =>
        (status == DisputeStatus.PendingApproval ? DisputeStatus.InReview : status).ToString();

    public static DisputeSummaryResponse From(Dispute d) => new(
        d.Id,
        d.Reference,
        d.TransactionId,
        d.Transaction.MerchantName,
        d.Transaction.OccurredAt,
        d.DisputedAmount.Minor,
        d.DisputedAmount.Currency,
        d.Reason.ToString(),
        ClientWording.ReasonLabel(d.Reason),
        ClientStatus(d.Status),
        ClientWording.StatusLabel(d.Status),
        d.Outcome?.ToString(),
        d.Priority == DisputePriority.High,
        d.SlaDueAt,
        d.CreatedAt,
        d.ClosedAt,
        d.Transaction.Amount.Minor);
}

/// <summary>One step on the client's timeline, worded for them.</summary>
/// <param name="By">"You", "Our team" or "Automatic": never a staff member's identity.</param>
/// <param name="Details">Labelled text for the step, such as the question asked or the reasons for a decline.</param>
/// <param name="ResolutionDate">The resolution date this step set: on lodging, on appeal, or when the date moved.</param>
internal sealed record TimelineEntry(
    DateTimeOffset At,
    string Type,
    string Title,
    string By,
    string Channel,
    IReadOnlyList<TimelineDetail> Details,
    string? NextSteps,
    DateTimeOffset? ResolutionDate);

internal sealed record TimelineDetail(string Label, string Text);

/// <summary>A supporting document on the dispute. The file itself is downloaded from its own address.</summary>
internal sealed record DocumentResponse(Guid Id, string FileName, string ContentType, long SizeBytes, DateTimeOffset AddedAt)
{
    public static DocumentResponse From(EvidenceFile e) => new(e.Id, e.FileName, e.ContentType, e.SizeBytes, e.AddedAt);
}

/// <param name="WhyThisDate">Why the resolution date is what it is, while the client is waiting for it.</param>
internal sealed record DisputeResponse(
    DisputeSummaryResponse Summary,
    string Description,
    int Version,
    ClientActions Actions,
    IReadOnlyList<TimelineEntry> Timeline,
    string? WhyThisDate,
    IReadOnlyList<DocumentResponse> Documents)
{
    // The detail keys a client may see, in the order they are shown, with their labels. Anything else stays internal.
    private static readonly (string Key, string Label)[] VisibleDetails =
    [
        ("question", "What we asked"),
        ("answer", "Your answer"),
        ("explanation", "Why we reached this decision"),
        ("considered", "What we looked at"),
        ("grounds", "Why you asked us to look again"),
        ("changeReason", "Why we need more time"),
        ("checks", "What we found"),
        ("fileName", "Document"),
    ];

    public static DisputeResponse From(Dispute d, ClientActions actions, string? whyThisDate) => new(
        DisputeSummaryResponse.From(d),
        d.Description,
        d.Version,
        actions,
        [.. d.Events.OrderBy(e => e.Sequence).Select(e => new TimelineEntry(
            e.OccurredAt,
            e.Type,
            ClientWording.EventTitle(e.Type),
            e.ActorType switch
            {
                ActorType.Client => "You",
                ActorType.System => "Automatic",
                _ => e.Channel is ContactChannel.Chat or ContactChannel.CallCentre or ContactChannel.Branch
                    ? "Our consultant, for you"
                    : "Our team",
            },
            e.Channel.ToString(),
            [.. VisibleDetails.Where(v => e.Data.ContainsKey(v.Key)).Select(v => new TimelineDetail(v.Label, e.Data[v.Key]))],
            e.Data.GetValueOrDefault("nextSteps"),
            e.Data.TryGetValue("slaDueAt", out var due) ? DateTimeOffset.Parse(due, CultureInfo.InvariantCulture) : null))],
        whyThisDate,
        [.. d.Evidence.OrderBy(e => e.AddedAt).Select(DocumentResponse.From)]);
}
