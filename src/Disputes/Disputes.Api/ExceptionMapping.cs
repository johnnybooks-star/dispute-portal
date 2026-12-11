using DisputePortal.Disputes.Application;
using DisputePortal.Disputes.Domain;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace DisputePortal.Disputes.Api;

/// <summary>
/// Turns the outcomes a client can cause into problem details with the right status code and a message written for
/// them. Anything else falls through to the default handler, which returns 500 without internal details.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>A broken business rule is 422, with every reason listed so the app can show them all at once.</item>
/// <item>An action that doesn't fit the dispute's status is 409.</item>
/// <item>An already open dispute is 409, with its reference and id so the app can link to it.</item>
/// <item>An Idempotency-Key reused for a different request is 422; nothing is lodged.</item>
/// <item>A change made against an old version is 412; a change without a version is 428.</item>
/// <item>Someone else's dispute, or one that doesn't exist, is 404 either way.</item>
/// </list>
/// </remarks>
internal sealed class ExceptionMapping(IProblemDetailsService problemDetails) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var problem = exception switch
        {
            DisputeRuleViolationException rules => Problem(StatusCodes.Status422UnprocessableEntity,
                "The dispute can't be accepted", rules.Message,
                ("violations", rules.Violations.Select(v => new { code = v.Code, message = v.Message }).ToArray())),
            InvalidDisputeTransitionException => Problem(StatusCodes.Status409Conflict,
                "Not possible right now", "That can't be done at this stage of the dispute. Please refresh to see where it is."),
            DisputeAlreadyOpenException open => Problem(StatusCodes.Status409Conflict,
                "Already disputed", open.Message,
                ("existing", open.Existing is { } e ? new { id = e.DisputeId, reference = e.Reference } : null)),
            SubmissionKeyReusedException reused => Problem(StatusCodes.Status422UnprocessableEntity,
                "Idempotency-Key already used", reused.Message),
            DisputeChangedException changed => Problem(StatusCodes.Status412PreconditionFailed,
                "The dispute has changed", changed.Message),
            NotFoundException notFound => Problem(StatusCodes.Status404NotFound, "Not found", notFound.Message),
            BadHttpRequestException bad => Problem(bad.StatusCode, "Bad request", bad.Message),
            _ => null,
        };

        if (problem is null)
        {
            return false;
        }

        httpContext.Response.StatusCode = problem.Status!.Value;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = problem,
            Exception = exception,
        });
    }

    private static ProblemDetails Problem(int status, string title, string detail, params (string Key, object? Value)[] extensions)
    {
        var problem = new ProblemDetails { Status = status, Title = title, Detail = detail };
        foreach (var (key, value) in extensions)
        {
            problem.Extensions[key] = value;
        }

        return problem;
    }
}
