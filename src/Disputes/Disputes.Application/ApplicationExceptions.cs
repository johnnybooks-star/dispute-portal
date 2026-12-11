namespace DisputePortal.Disputes.Application;

/// <summary>
/// The dispute or transaction does not exist, or belongs to someone else. Both cases give the same answer, so the API
/// never confirms that another client's dispute exists. The API returns 404 Not Found.
/// </summary>
public sealed class NotFoundException : Exception
{
    public NotFoundException()
        : base("Not found.")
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
        : base($"You already have an open dispute for this transaction ({existing?.Reference}).")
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
        : base("This dispute has changed since you opened it. Please look at the latest version and try again.")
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
