using DisputePortal.BuildingBlocks.Hosting;
using DisputePortal.Disputes.Application;
using DisputePortal.Disputes.Domain;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Net.Http.Headers;

namespace DisputePortal.Disputes.Api;

/// <summary>
/// The client's endpoints: their profile, their transactions, and their disputes. The client is identified by the
/// gateway, never by anything the browser sends (see <see cref="CustomerIdentity"/>).
/// </summary>
/// <remarks>
/// Changes to a dispute must say which version they were made against, in an If-Match header with the dispute's ETag.
/// A change made against an older version is refused with 412, so a client acting in two tabs, or at the same moment
/// as a consultant, never overwrites something they have not seen.
/// </remarks>
internal static class CustomerEndpoints
{
    public static IEndpointRouteBuilder MapCustomerEndpoints(this IEndpointRouteBuilder app)
    {
        var v1 = app.NewVersionedApi("Customer")
            .MapGroup("/api/v{version:apiVersion}")
            .HasApiVersion(1.0)
            .RequireCustomerIdentity();

        v1.MapGet("/me", GetProfileAsync).WithName("GetProfile");
        v1.MapGet("/transactions", ListTransactionsAsync).WithName("ListTransactions");
        v1.MapGet("/disputes", ListDisputesAsync).WithName("ListDisputes");
        v1.MapGet("/disputes/{id:guid}", GetDisputeAsync).WithName("GetDispute");
        v1.MapPost("/disputes", SubmitAsync).WithName("SubmitDispute");
        v1.MapPost("/disputes/reason-check", CheckReasonAsync).WithName("CheckReason");
        v1.MapPost("/disputes/{id:guid}/withdraw", WithdrawAsync).WithName("WithdrawDispute");
        v1.MapPost("/disputes/{id:guid}/answer", AnswerAsync).WithName("AnswerQuestion");
        v1.MapPost("/disputes/{id:guid}/appeal", AppealAsync).WithName("AppealDispute");
        v1.MapPut("/disputes/{id:guid}/hardship", SetHardshipAsync).WithName("SetHardship");
        v1.MapPost("/disputes/{id:guid}/evidence", AddDocumentAsync).WithName("AddDocument")
            .WithMetadata(new LargeRequestBody(MaxUploadBytes, "Please choose a file of up to 5 MB."))
            .RequireRateLimiting(UploadLimiter);
        v1.MapGet("/disputes/{id:guid}/evidence/{evidenceId:guid}", DownloadDocumentAsync).WithName("DownloadDocument");

        return app;
    }

    /// <summary>
    /// The limit on uploads an instance works on at once. Each holds its file in memory while it is scanned and
    /// stored, so this, not the number of clients, bounds the memory uploads can take. Set in Program.cs.
    /// </summary>
    public const string UploadLimiter = "document-uploads";

    private static async Task<Results<Ok<ProfileResponse>, NotFound>> GetProfileAsync(
        HttpContext http, ClientDisputes disputes, CancellationToken cancellationToken) =>
        await disputes.FindCustomerAsync(CustomerIdentity.Of(http), cancellationToken) is { } profile
            ? TypedResults.Ok(new ProfileResponse(profile.FirstName))
            : TypedResults.NotFound();

    private static async Task<Ok<IReadOnlyList<TransactionResponse>>> ListTransactionsAsync(
        HttpContext http, ClientDisputes disputes, CancellationToken cancellationToken)
    {
        var views = await disputes.ListTransactionsAsync(CustomerIdentity.Of(http), cancellationToken);
        return TypedResults.Ok<IReadOnlyList<TransactionResponse>>([.. views.Select(TransactionResponse.From)]);
    }

    /// <summary>
    /// The client's disputes. <c>view=active</c> lists those still open, including declined disputes that can still be
    /// appealed; <c>view=history</c> lists those that have ended. Without a view, all of them.
    /// </summary>
    private static async Task<Results<Ok<IReadOnlyList<DisputeSummaryResponse>>, ProblemHttpResult>> ListDisputesAsync(
        HttpContext http, ClientDisputes disputes, string? view, CancellationToken cancellationToken)
    {
        Func<Dispute, bool>? filter = view switch
        {
            null or "" => _ => true,
            "active" => d => DisputeTransitions.IsActive(d.Status),
            "history" => d => !DisputeTransitions.IsActive(d.Status),
            _ => null,
        };

        if (filter is null)
        {
            return TypedResults.Problem(detail: "The view must be 'active' or 'history'.", statusCode: StatusCodes.Status400BadRequest);
        }

        var all = await disputes.ListAsync(CustomerIdentity.Of(http), cancellationToken);
        return TypedResults.Ok<IReadOnlyList<DisputeSummaryResponse>>([.. all.Where(filter).Select(DisputeSummaryResponse.From)]);
    }

    private static async Task<Ok<DisputeResponse>> GetDisputeAsync(
        HttpContext http, Guid id, ClientDisputes disputes, CancellationToken cancellationToken)
    {
        var dispute = await disputes.GetAsync(CustomerIdentity.Of(http), id, cancellationToken);
        return Respond(http, dispute, disputes);
    }

    /// <summary>
    /// Lodges a dispute. With an Idempotency-Key, a retry of the same request gets 201 with the dispute the first
    /// attempt created, as it is now, marked with <c>Idempotent-Replayed: true</c>. A retry is answered the same way
    /// as the original so a client that lost the first response can carry on as if it had arrived.
    /// </summary>
    private static async Task<Created<DisputeResponse>> SubmitAsync(
        HttpContext http, SubmitDisputeRequest request, ClientDisputes disputes, CancellationToken cancellationToken)
    {
        var submission = await disputes.SubmitAsync(
            CustomerIdentity.Of(http),
            new SubmitDisputeCommand(request.TransactionId, request.Reason, request.Description, request.AmountMinor, request.Hardship),
            IdempotencyKey(http),
            cancellationToken);

        var dispute = submission.Dispute;
        var body = DisputeResponse.From(dispute, disputes.ActionsFor(dispute), disputes.WhyThisDate(dispute));
        http.Response.Headers.ETag = ETagOf(dispute);
        if (submission.Replayed)
        {
            http.Response.Headers[ReplayedHeader] = "true";
        }

        return TypedResults.Created($"/api/v1/disputes/{dispute.Id}", body);
    }

    /// <summary>
    /// Checks, before lodging, whether the client's words fit the reason they chose. It reads and suggests only: nothing
    /// is stored, so it needs no idempotency key, and the gateway counts it against the client's change budget.
    /// </summary>
    private static async Task<Ok<ReasonCheckResponse>> CheckReasonAsync(
        HttpContext http, ReasonCheckRequest request, ClientDisputes disputes, CancellationToken cancellationToken)
    {
        var suggestion = await disputes.CheckReasonAsync(
            CustomerIdentity.Of(http), request.TransactionId, request.Reason, request.Description, cancellationToken);
        return TypedResults.Ok(new ReasonCheckResponse(suggestion is null ? null : ReasonSuggestionResponse.From(suggestion)));
    }

    private static async Task<Ok<DisputeResponse>> WithdrawAsync(
        HttpContext http, Guid id, ClientDisputes disputes, CancellationToken cancellationToken)
    {
        var dispute = await disputes.WithdrawAsync(CustomerIdentity.Of(http), id, ExpectedVersion(http), cancellationToken);
        return Respond(http, dispute, disputes);
    }

    private static async Task<Ok<DisputeResponse>> AnswerAsync(
        HttpContext http, Guid id, TextRequest request, ClientDisputes disputes, CancellationToken cancellationToken)
    {
        var dispute = await disputes.AnswerAsync(CustomerIdentity.Of(http), id, ExpectedVersion(http), request.Text, cancellationToken);
        return Respond(http, dispute, disputes);
    }

    private static async Task<Ok<DisputeResponse>> AppealAsync(
        HttpContext http, Guid id, TextRequest request, ClientDisputes disputes, CancellationToken cancellationToken)
    {
        var dispute = await disputes.AppealAsync(CustomerIdentity.Of(http), id, ExpectedVersion(http), request.Text, cancellationToken);
        return Respond(http, dispute, disputes);
    }

    private static async Task<Ok<DisputeResponse>> SetHardshipAsync(
        HttpContext http, Guid id, HardshipRequest request, ClientDisputes disputes, CancellationToken cancellationToken)
    {
        var dispute = await disputes.SetHardshipAsync(
            CustomerIdentity.Of(http), id, ExpectedVersion(http), request.Hardship, cancellationToken);
        return Respond(http, dispute, disputes);
    }

    private static Ok<DisputeResponse> Respond(HttpContext http, Dispute dispute, ClientDisputes disputes)
    {
        http.Response.Headers.ETag = ETagOf(dispute);
        return TypedResults.Ok(DisputeResponse.From(dispute, disputes.ActionsFor(dispute), disputes.WhyThisDate(dispute)));
    }

    internal static string ETagOf(Dispute dispute) => $"\"{dispute.Version}\"";

    /// <summary>The largest document, plus room for the multipart form around it.</summary>
    internal const long MaxUploadBytes = EvidenceRules.MaxSizeBytes + (64 * 1024);

    /// <summary>
    /// Adds one document, sent as multipart/form-data in a field called "file", against the version the client was
    /// looking at (If-Match). The whole form is read in memory: a document never touches this server's disk.
    /// </summary>
    private static async Task<Results<Ok<DisputeResponse>, ProblemHttpResult>> AddDocumentAsync(
        HttpContext http, Guid id, ClientDisputes disputes, DisputeEvidence evidence, CancellationToken cancellationToken)
    {
        if (!http.Request.HasFormContentType)
        {
            return TypedResults.Problem(detail: "Send the document as multipart/form-data, in a field called \"file\".",
                statusCode: StatusCodes.Status415UnsupportedMediaType);
        }

        // Whether this client may add a document to this dispute at all, before 5 MB of it is read.
        var version = ExpectedVersion(http);
        await evidence.CheckCanAddAsync(CustomerIdentity.Of(http), id, version, cancellationToken);

        var form = await http.Request.ReadFormAsync(cancellationToken);
        if (form.Files is not [{ Name: "file" } file])
        {
            return TypedResults.Problem(detail: "Send one document at a time, in a field called \"file\".",
                statusCode: StatusCodes.Status400BadRequest);
        }

        await using var content = file.OpenReadStream();
        var dispute = await evidence.AddAsync(
            CustomerIdentity.Of(http), id, version, file.FileName, content, cancellationToken);
        return Respond(http, dispute, disputes);
    }

    private static async Task<FileContentHttpResult> DownloadDocumentAsync(
        HttpContext http, Guid id, Guid evidenceId, DisputeEvidence evidence, CancellationToken cancellationToken)
    {
        var (file, content) = await evidence.OpenForClientAsync(CustomerIdentity.Of(http), id, evidenceId, cancellationToken);
        return Download(http, file, content);
    }

    /// <summary>
    /// A document as a download, never shown inline: the browser saves it rather than opening it in the app's own
    /// origin, so even a document crafted to run in a browser can't act as the app.
    /// </summary>
    internal static FileContentHttpResult Download(HttpContext http, EvidenceFile file, byte[] content)
    {
        http.Response.Headers.CacheControl = "no-store";
        return TypedResults.File(content, file.ContentType, file.FileName);
    }

    private const string IdempotencyKeyHeader = "Idempotency-Key";
    private const string ReplayedHeader = "Idempotent-Replayed";

    /// <summary>
    /// The client's Idempotency-Key, or null when none was sent. One value only, in the shape
    /// <see cref="SubmissionKey.IsValidKey"/> accepts; anything else is a client error, refused before any work.
    /// </summary>
    private static string? IdempotencyKey(HttpContext http)
    {
        var values = http.Request.Headers[IdempotencyKeyHeader];
        if (values.Count == 0)
        {
            return null;
        }

        if (values.Count == 1 && SubmissionKey.IsValidKey(values[0]))
        {
            return values[0];
        }

        throw new BadHttpRequestException(
            "An Idempotency-Key is one value of 16 to 64 letters, digits, hyphens or underscores. A UUID works well.",
            StatusCodes.Status400BadRequest);
    }

    /// <summary>The version in the If-Match header. Missing or malformed is refused with 428.</summary>
    internal static int ExpectedVersion(HttpContext http)
    {
        var header = http.Request.Headers[HeaderNames.IfMatch].ToString();
        // "*" means "any version", which is exactly what this check exists to refuse, so it counts as no version.
        if (EntityTagHeaderValue.TryParse(header, out var tag) && !tag.IsWeak && tag.Tag.Length > 2
            && int.TryParse(tag.Tag.AsSpan(1, tag.Tag.Length - 2), out var version))
        {
            return version;
        }

        throw new BadHttpRequestException(
            "Send the dispute's ETag in an If-Match header, so a change is never made to a version you haven't seen.",
            StatusCodes.Status428PreconditionRequired);
    }
}

/// <summary>
/// Marks an endpoint as protected by <see cref="CustomerIdentity"/>. Added together with the filter by
/// <see cref="CustomerIdentityExtensions.RequireCustomerIdentity"/>, so a test can prove every API endpoint is either
/// protected or marked public on purpose.
/// </summary>
public sealed class CustomerIdentityRequired;

internal static class CustomerIdentityExtensions
{
    /// <summary>Requires the signed-in client on every endpoint in the group, and says so in the endpoint metadata.</summary>
    public static RouteGroupBuilder RequireCustomerIdentity(this RouteGroupBuilder group) =>
        group.AddEndpointFilter<CustomerIdentity>().WithMetadata(new CustomerIdentityRequired());
}

/// <summary>
/// Reads the client's id from the X-Customer-Id header. Only the gateway can set it: the gateway removes any value the
/// browser sends and adds the signed-in client's, and the API is not reachable except through the gateway. Requests
/// without it are refused with 401.
/// </summary>
internal sealed class CustomerIdentity : IEndpointFilter
{
    public const string Header = "X-Customer-Id";

    private const string ItemKey = "customer-id";

    public static Guid Of(HttpContext http) => (Guid)http.Items[ItemKey]!;

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var sent = http.Request.Headers[Header].ToString();
        if (!Guid.TryParse(sent, out var customerId) || customerId == Guid.Empty
            || !http.RequestServices.GetRequiredService<IdentitySigningKey>().Accepts(http, new(sent, null, null, null)))
        {
            return TypedResults.Problem(
                title: "Please sign in",
                detail: "Please sign in to see your transactions and disputes.",
                statusCode: StatusCodes.Status401Unauthorized);
        }

        http.Items[ItemKey] = customerId;
        return await next(context);
    }
}
