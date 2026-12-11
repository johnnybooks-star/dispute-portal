namespace DisputePortal.Disputes.Domain;

/// <summary>A requested status change is not allowed from the dispute's current status. The API returns 409 Conflict.</summary>
public sealed class InvalidDisputeTransitionException : InvalidOperationException
{
    public InvalidDisputeTransitionException(DisputeStatus from, DisputeStatus to)
        : base($"A dispute cannot move from {from} to {to}.")
    {
        From = from;
        To = to;
    }

    /// <summary>An action that does not change the status, such as moving the resolution date, is not possible now.</summary>
    public InvalidDisputeTransitionException(DisputeStatus status, string action)
        : base($"{action} is not possible while a dispute is {status}.")
    {
        From = status;
        To = status;
    }

    public InvalidDisputeTransitionException()
    {
    }

    public InvalidDisputeTransitionException(string message)
        : base(message)
    {
    }

    public InvalidDisputeTransitionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public DisputeStatus From { get; }

    public DisputeStatus To { get; }
}

/// <summary>
/// A business rule was broken, for example disputing a pending transaction. Each reason carries a message written
/// for the client. The API returns 422 Unprocessable Entity with the messages.
/// </summary>
public sealed class DisputeRuleViolationException : InvalidOperationException
{
    public DisputeRuleViolationException(IReadOnlyList<RuleViolation> violations)
        : base(string.Join(" ", violations.Select(v => v.Message)))
    {
        Violations = violations;
    }

    public DisputeRuleViolationException(RuleViolation violation)
        : this([violation])
    {
    }

    public DisputeRuleViolationException()
    {
    }

    public DisputeRuleViolationException(string message)
        : base(message)
    {
    }

    public DisputeRuleViolationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public IReadOnlyList<RuleViolation> Violations { get; } = [];
}

/// <summary>One broken rule: a stable code for programs and a plain-English message for people.</summary>
public sealed record RuleViolation(string Code, string Message);
