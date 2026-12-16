using DisputePortal.Disputes.Application;
using DisputePortal.Disputes.Domain;
using Microsoft.AspNetCore.Http.HttpResults;

namespace DisputePortal.Disputes.Api;

/// <summary>
/// The staff workbench: the work queue, claiming a case, and every decision on it. Staff are identified by the
/// gateway (see <see cref="StaffIdentity"/>); the rules on who may do what, including four eyes, are the domain's.
/// Every change needs the case's ETag in If-Match, so two people never overwrite each other's work.
/// </summary>
internal static partial class StaffEndpoints
{
    /// <summary>
    /// Where security events are logged: staff opening a client's documents. Kept apart from the application's own
    /// logs, so the log store can keep them longer and alert on them.
    /// </summary>
    public const string SecurityCategory = "DisputePortal.Security";

    public static IEndpointRouteBuilder MapStaffEndpoints(this IEndpointRouteBuilder app)
    {
        var staff = app.NewVersionedApi("Staff")
            .MapGroup("/api/v{version:apiVersion}/staff")
            .HasApiVersion(1.0)
            .RequireStaffIdentity();

        staff.MapGet("/me", (HttpContext http) =>
            TypedResults.Ok(new StaffProfileResponse(StaffIdentity.Of(http).FirstName, StaffIdentity.Of(http).Role.ToString())))
            .WithName("GetStaffProfile");
        staff.MapGet("/work", GetWorkAsync).WithName("GetStaffWork");
        staff.MapPost("/work/claim-next", ClaimNextAsync).WithName("ClaimNextCase");
        staff.MapGet("/disputes/{id:guid}", GetCaseAsync).WithName("GetStaffCase");
        staff.MapGet("/disputes/{id:guid}/evidence/{evidenceId:guid}", DownloadDocumentAsync).WithName("DownloadStaffDocument");
        staff.MapPost("/disputes/{id:guid}/claim", (HttpContext h, Guid id, StaffDisputes s, StaffDirectory d, DisputePolicy p, TimeProvider c, CancellationToken ct) =>
            ChangeAsync(h, s, d, p, c, (who, v) => s.ClaimAsync(who, id, v, ct), ct)).WithName("ClaimCase");
        staff.MapPost("/disputes/{id:guid}/request-info", (HttpContext h, Guid id, StaffTextRequest body, StaffDisputes s, StaffDirectory d, DisputePolicy p, TimeProvider c, CancellationToken ct) =>
            ChangeAsync(h, s, d, p, c, (who, v) => s.RequestInformationAsync(who, id, v, body.Text, ct), ct)).WithName("RequestInformation");
        staff.MapPost("/disputes/{id:guid}/uphold", (HttpContext h, Guid id, StaffDisputes s, StaffDirectory d, DisputePolicy p, TimeProvider c, CancellationToken ct) =>
            ChangeAsync(h, s, d, p, c, (who, v) => s.UpholdAsync(who, id, v, ct), ct)).WithName("UpholdDispute");
        staff.MapPost("/disputes/{id:guid}/decline", (HttpContext h, Guid id, StaffDeclineRequest body, StaffDisputes s, StaffDirectory d, DisputePolicy p, TimeProvider c, CancellationToken ct) =>
            ChangeAsync(h, s, d, p, c, (who, v) => s.DeclineAsync(who, id, v, new DeclineExplanation(body.Reasons, body.Considered), ct), ct)).WithName("DeclineDispute");
        staff.MapPost("/disputes/{id:guid}/resolution-date", (HttpContext h, Guid id, StaffDateRequest body, StaffDisputes s, StaffDirectory d, DisputePolicy p, TimeProvider c, CancellationToken ct) =>
            ChangeAsync(h, s, d, p, c, (who, v) => s.ChangeResolutionDateAsync(who, id, v, body.Date, body.Reason, ct), ct)).WithName("ChangeResolutionDate");
        staff.MapPost("/disputes/{id:guid}/complete", (HttpContext h, Guid id, StaffCompleteRequest body, StaffDisputes s, StaffDirectory d, DisputePolicy p, TimeProvider c, CancellationToken ct) =>
            ChangeAsync(h, s, d, p, c, (who, v) => s.CompleteResolutionAsync(who, id, v, ParseOutcome(body.Outcome), ct), ct)).WithName("CompleteResolution");
        staff.MapPost("/disputes/{id:guid}/approve", (HttpContext h, Guid id, StaffDisputes s, StaffDirectory d, DisputePolicy p, TimeProvider c, CancellationToken ct) =>
            ChangeAsync(h, s, d, p, c, (who, v) => s.ApproveCreditAsync(who, id, v, ct), ct)).WithName("ApproveCredit");
        staff.MapPost("/disputes/{id:guid}/reject", (HttpContext h, Guid id, StaffDeclineRequest body, StaffDisputes s, StaffDirectory d, DisputePolicy p, TimeProvider c, CancellationToken ct) =>
            ChangeAsync(h, s, d, p, c, (who, v) => s.RejectCreditAsync(who, id, v, new DeclineExplanation(body.Reasons, body.Considered), ct), ct)).WithName("RejectCredit");

        return app;
    }

    private static async Task<Ok<StaffWorkResponse>> GetWorkAsync(
        HttpContext http, StaffDisputes disputes, StaffDirectory directory, TimeProvider clock, CancellationToken cancellationToken)
    {
        var work = await disputes.QueueAsync(StaffIdentity.Of(http), cancellationToken);
        var now = clock.GetUtcNow();
        IReadOnlyList<StaffCaseSummary> Lines(IReadOnlyList<Dispute> list) => [.. list.Select(d => StaffCaseSummary.From(d, now, directory))];
        return TypedResults.Ok(new StaffWorkResponse(Lines(work.Unassigned), Lines(work.Mine), Lines(work.Approvals), Lines(work.WaitingOnClients)));
    }

    private static async Task<Ok<StaffCaseResponse>> ClaimNextAsync(
        HttpContext http, StaffDisputes disputes, StaffDirectory directory, DisputePolicy policy, TimeProvider clock, CancellationToken cancellationToken)
    {
        var dispute = await disputes.ClaimNextAsync(StaffIdentity.Of(http), cancellationToken);
        return await RespondAsync(http, dispute, disputes, directory, policy, clock, cancellationToken);
    }

    /// <summary>
    /// A client's document for a member of staff. Any of the disputes team may open a case and its documents, as they
    /// cover each other's clients; each opening is recorded as a security event, with ids and never the file's name.
    /// </summary>
    private static async Task<FileContentHttpResult> DownloadDocumentAsync(
        HttpContext http, Guid id, Guid evidenceId, DisputeEvidence evidence, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        var (file, content) = await evidence.OpenForStaffAsync(id, evidenceId, cancellationToken);
        var security = loggers.CreateLogger(SecurityCategory);
        var staffId = StaffIdentity.Of(http).Id;
        LogDocumentOpened(security, staffId, id, evidenceId);
        return CustomerEndpoints.Download(http, file, content);
    }

    [LoggerMessage(EventId = 7001, EventName = "StaffOpenedDocument", Level = LogLevel.Information,
        Message = "Staff {StaffId} opened document {EvidenceId} on dispute {DisputeId}")]
    private static partial void LogDocumentOpened(ILogger logger, Guid staffId, Guid disputeId, Guid evidenceId);

    private static async Task<Ok<StaffCaseResponse>> GetCaseAsync(
        HttpContext http, Guid id, StaffDisputes disputes, StaffDirectory directory, DisputePolicy policy, TimeProvider clock, CancellationToken cancellationToken) =>
        await RespondAsync(http, await disputes.GetAsync(id, cancellationToken), disputes, directory, policy, clock, cancellationToken);

    private static async Task<Ok<StaffCaseResponse>> ChangeAsync(
        HttpContext http, StaffDisputes disputes, StaffDirectory directory, DisputePolicy policy, TimeProvider clock,
        Func<StaffMember, int, Task<Dispute>> change, CancellationToken cancellationToken)
    {
        var dispute = await change(StaffIdentity.Of(http), CustomerEndpoints.ExpectedVersion(http));
        return await RespondAsync(http, dispute, disputes, directory, policy, clock, cancellationToken);
    }

    private static async Task<Ok<StaffCaseResponse>> RespondAsync(
        HttpContext http, Dispute dispute, StaffDisputes disputes, StaffDirectory directory, DisputePolicy policy, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var sameMerchant = await disputes.SameMerchantAsync(dispute, cancellationToken);
        http.Response.Headers.ETag = CustomerEndpoints.ETagOf(dispute);
        return TypedResults.Ok(StaffCaseResponse.From(
            dispute, sameMerchant, disputes.ActionsFor(dispute, StaffIdentity.Of(http)), policy, clock.GetUtcNow(), directory));
    }

    private static DisputeOutcome ParseOutcome(string? outcome) =>
        Enum.TryParse<DisputeOutcome>(outcome, ignoreCase: false, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : throw new DisputeRuleViolationException(new RuleViolation("OutcomeNotARefund", "Choose how the money went back: refunded or reversed."));
}
