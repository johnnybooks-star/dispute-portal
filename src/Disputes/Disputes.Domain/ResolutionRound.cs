namespace DisputePortal.Disputes.Domain;

/// <summary>What last set a dispute's resolution date, so the client can be told why the date is what it is.</summary>
public enum ResolutionRound
{
    /// <summary>The date set when the dispute was lodged.</summary>
    Lodged,

    /// <summary>The date set again when the client appealed.</summary>
    Appealed,

    /// <summary>A consultant moved the date, with a reason on the timeline.</summary>
    Moved,
}
