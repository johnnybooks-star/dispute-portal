namespace DisputePortal.Disputes.Application;

/// <summary>
/// The dispute or transaction does not exist, or belongs to someone else. Both cases give the same answer, so the API
/// never confirms that another client's dispute exists. The API returns 404 Not Found.
/// </summary>
public sealed class NotFoundException : Exception
{
    public NotFoundException()
        : base("We couldn't find that. Please check the link, or go back to your disputes.")
    {
    }

    public NotFoundException(string message)
        : base(message)
    {
    }

    public NotFoundException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>The transaction already has an open dispute. The API returns 409 Conflict with its reference.</summary>
public sealed class DisputeAlreadyOpenException : Exception
{
    public DisputeAlreadyOpenException(OpenDispute existing)
        : base($"You've already disputed this transaction ({existing?.Reference}), and we're working on it.")
    {
        Existing = existing;
    }

    public DisputeAlreadyOpenException()
    {
    }

    public DisputeAlreadyOpenException(string message)
        : base(message)
    {
    }

    public DisputeAlreadyOpenException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public OpenDispute? Existing { get; }
}

/// <summary>
/// The dispute changed since the client last read it, for example in another tab or by a consultant. The API returns
/// 412 Precondition Failed, and the app reloads the dispute instead of overwriting the change.
/// </summary>
public sealed class DisputeChangedException : Exception
{
    public DisputeChangedException()
        : base("Your dispute was updated while you had it open. We've loaded the latest version, so please check it "
            + "and try again.")
    {
    }

    public DisputeChangedException(string message)
        : base(message)
    {
    }

    public DisputeChangedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Another request with the same Idempotency-Key was saved first, typically a retry racing the original. The caller
/// looks up the dispute that request created instead of reporting an error.
/// </summary>
public sealed class SubmissionKeyTakenException : Exception
{
    public SubmissionKeyTakenException()
        : base("A dispute was already lodged with this Idempotency-Key.")
    {
    }

    public SubmissionKeyTakenException(string message)
        : base(message)
    {
    }

    public SubmissionKeyTakenException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// The Idempotency-Key was already used to lodge a dispute with a different request. That is a mistake in the
/// client, not a retry, so nothing is lodged and the API returns 422 Unprocessable Content.
/// </summary>
public sealed class SubmissionKeyReusedException : Exception
{
    public SubmissionKeyReusedException()
        : base("This Idempotency-Key was already used to lodge a different dispute. Use a new key for a new request.")
    {
    }

    public SubmissionKeyReusedException(string message)
        : base(message)
    {
    }

    public SubmissionKeyReusedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// The member of staff is signed in but their role doesn't allow this, for example an agent approving a credit, which
/// only a supervisor may do. The API returns 403 Forbidden.
/// </summary>
public sealed class StaffNotAllowedException : Exception
{
    public StaffNotAllowedException()
        : base("Your role doesn't allow this.")
    {
    }

    public StaffNotAllowedException(string message)
        : base(message)
    {
    }

    public StaffNotAllowedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Core banking could not answer in time, after retries, or is being given a rest by the circuit breaker. What needs
/// it waits; disputes that are already stored don't need it and keep working.
/// </summary>
public sealed class CoreBankingUnavailableException : Exception
{
    public CoreBankingUnavailableException()
        : base("We can't reach your bank records right now.")
    {
    }

    public CoreBankingUnavailableException(string message)
        : base(message)
    {
    }

    public CoreBankingUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
