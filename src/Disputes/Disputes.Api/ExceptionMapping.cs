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
/// <item>Core banking not answering is 503 with Retry-After, and a message that says the client's disputes are safe.</item>
/// <item>A document that is too large is 413, of the wrong type 415, unsafe 422; a scanner or store not answering is 503.</item>
/// </list>
/// </remarks>
internal sealed class ExceptionMapping(IProblemDetailsService problemDetails) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var problem = exception switch
        {
            DisputeRuleViolationException rules => Problem(StatusCodes.Status422UnprocessableEntity,
                "Please check a few things", rules.Message,
                ("violations", rules.Violations.Select(v => new { code = v.Code, message = v.Message }).ToArray())),
            InvalidDisputeTransitionException => Problem(StatusCodes.Status409Conflict,
                "That's not possible right now",
                "That step isn't available at this stage of your dispute. Please refresh the page to see the latest."),
            DisputeAlreadyOpenException open => Problem(StatusCodes.Status409Conflict,
                "You've already disputed this", open.Message,
                ("existing", open.Existing is { } e ? new { id = e.DisputeId, reference = e.Reference } : null)),
            SubmissionKeyReusedException reused => Problem(StatusCodes.Status422UnprocessableEntity,
                "Idempotency-Key already used", reused.Message),
            DisputeChangedException changed => Problem(StatusCodes.Status412PreconditionFailed,
                "Your dispute was updated", changed.Message),
            StaffNotAllowedException notAllowed => Problem(StatusCodes.Status403Forbidden, "Your role doesn't allow this", notAllowed.Message),
            NotFoundException notFound => Problem(StatusCodes.Status404NotFound, "We couldn't find that", notFound.Message),
            CoreBankingUnavailableException => Problem(StatusCodes.Status503ServiceUnavailable,
                "We can't load this right now",
                "We're having trouble reaching your bank records. Your disputes are safe and still being worked on. Please try again in a minute."),
            DocumentNotAcceptedException document => Problem(document.Problem switch
                {
                    DocumentProblem.TooLarge => StatusCodes.Status413PayloadTooLarge,
                    DocumentProblem.UnsupportedType => StatusCodes.Status415UnsupportedMediaType,
                    _ => StatusCodes.Status422UnprocessableEntity,
                }, "We couldn't add that document", document.Message),
            MalwareScannerUnavailableException or EvidenceStoreUnavailableException => Problem(StatusCodes.Status503ServiceUnavailable,
                "We can't take documents right now",
                "We couldn't add your document just now. Your dispute is safe and nothing has changed. Please try again in a minute."),
            BadHttpRequestException bad => Problem(bad.StatusCode, "Something went wrong with that request", bad.Message),
            _ => null,
        };

        if (problem is null)
        {
            return false;
        }

        httpContext.Response.StatusCode = problem.Status!.Value;
        if (exception is CoreBankingUnavailableException)
        {
            // Long enough for the circuit breaker to try core banking again, short enough not to lose the client.
            httpContext.Response.Headers.RetryAfter = "30";
        }
        else if (exception is MalwareScannerUnavailableException or EvidenceStoreUnavailableException)
        {
            httpContext.Response.Headers.RetryAfter = "60";
        }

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
