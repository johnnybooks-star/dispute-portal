using DisputePortal.Disputes.Application;
using DisputePortal.Disputes.Domain;

namespace DisputePortal.Disputes.Api;

// Request and response bodies for the staff workbench. Staff see what they need to decide: the client's own words,
// the transaction, the client's other payments to the merchant and every step, including internal ones. Never sent
// to clients.

internal sealed record StaffProfileResponse(string FirstName, string Role);

/// <summary>A case as a line in the queue.</summary>
/// <param name="Sla">"OnTrack", "AtRisk" (due within three days) or "Breached", for the badge.</param>
internal sealed record StaffCaseSummary(
    Guid Id,
    string Reference,
    string Merchant,
    long AmountMinor,
    string Reason,
    string ReasonLabel,
    string Status,
    bool Urgent,
    DateTimeOffset SlaDueAt,
    string Sla,
    DateTimeOffset CreatedAt,
    string? AssignedTo)
{
    public static StaffCaseSummary From(Dispute d, DateTimeOffset now, StaffDirectory directory) => new(
        d.Id,
        d.Reference,
        d.Transaction.MerchantName,
        d.DisputedAmount.Minor,
        d.Reason.ToString(),
        ClientWording.ReasonLabel(d.Reason),
        d.Status.ToString(),
        d.Priority == DisputePriority.High,
        d.SlaDueAt,
        now > d.SlaDueAt ? "Breached" : d.SlaDueAt - now <= TimeSpan.FromDays(3) ? "AtRisk" : "OnTrack",
        d.CreatedAt,
        d.AssignedAgentId is { } agent ? directory.NameOf(agent) : null);
}

internal sealed record StaffWorkResponse(
    IReadOnlyList<StaffCaseSummary> Unassigned,
    IReadOnlyList<StaffCaseSummary> Mine,
    IReadOnlyList<StaffCaseSummary> Approvals,
    IReadOnlyList<StaffCaseSummary> WaitingOnClients);

internal sealed record StaffTransaction(string Id, DateTimeOffset OccurredAt, long AmountMinor, string Channel, string Status, string? CardLast4);

/// <summary>One step on the case's timeline, with who did it. Internal steps are included.</summary>
internal sealed record StaffTimelineEntry(
    int Sequence,
    DateTimeOffset At,
    string Type,
    string ClientTitle,
    string By,
    string Channel,
    IReadOnlyDictionary<string, string> Data);

/// <summary>A document the client added. <paramref name="Scanned"/> is false only in local environments without a scanner.</summary>
internal sealed record StaffDocument(Guid Id, string FileName, string ContentType, long SizeBytes, DateTimeOffset AddedAt, bool Scanned);

internal sealed record StaffCaseResponse(
    StaffCaseSummary Summary,
    string Description,
    long TransactionAmountMinor,
    StaffTransaction Transaction,
    IReadOnlyList<StaffTransaction>? SameMerchant,
    int Version,
    StaffActions Actions,
    string? ApprovalNote,
    IReadOnlyList<StaffTimelineEntry> Timeline,
    IReadOnlyList<StaffDocument> Documents)
{
    public static StaffCaseResponse From(
        Dispute d, IReadOnlyList<TransactionSnapshot>? sameMerchant, StaffActions actions, DisputePolicy policy, DateTimeOffset now,
        StaffDirectory directory) => new(
        StaffCaseSummary.From(d, now, directory),
        d.Description,
        d.Transaction.Amount.Minor,
        Of(d.Transaction),
        sameMerchant is null ? null : [.. sameMerchant.Select(Of)],
        d.Version,
        actions,
        d.DisputedAmount > policy.ApprovalThreshold
            ? $"Upholding this asks a supervisor to approve the credit, because it is over R{policy.ApprovalThreshold.Minor / 100:N0}."
            : null,
        [.. d.Events.OrderBy(e => e.Sequence).Select(e => new StaffTimelineEntry(
            e.Sequence,
            e.OccurredAt,
            e.Type,
            ClientWording.EventTitle(e.Type),
            e.ActorType switch
            {
                ActorType.Client => "Client",
                ActorType.System => "Automatic",
                _ => Guid.TryParse(e.ActorId, out var staffId) ? directory.NameOf(staffId) : "Staff",
            },
            e.Channel.ToString(),
            e.Data))],
        [.. d.Evidence.OrderBy(e => e.AddedAt).Select(e => new StaffDocument(
            e.Id, e.FileName, e.ContentType, e.SizeBytes, e.AddedAt, e.Scan == MalwareScan.Clean))]);

    private static StaffTransaction Of(TransactionSnapshot t) =>
        new(t.TransactionId, t.OccurredAt, t.Amount.Minor, t.Channel.ToString(), t.Status.ToString(), t.CardLast4);
}

internal sealed record StaffTextRequest(string Text);

internal sealed record StaffDeclineRequest(string Reasons, string Considered);

internal sealed record StaffDateRequest(DateOnly Date, string Reason);

internal sealed record StaffCompleteRequest(string Outcome);

/// <summary>
/// Staff first names by id, for the workbench only: the client's timeline always says "Our team". Configured per
/// environment; with sign-in, names come from the identity provider.
/// </summary>
internal sealed class StaffDirectory(IReadOnlyDictionary<Guid, string> names)
{
    public string NameOf(Guid id) => names.TryGetValue(id, out var name) ? name : $"Staff {id.ToString()[^4..]}";
}
