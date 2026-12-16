using DisputePortal.Disputes.Domain;

namespace DisputePortal.Disputes.Application;

/// <summary>
/// Read access to core banking: who the client is and their transactions. Core banking is the system of record for
/// transactions; the portal never stores them, except as a snapshot on each dispute.
/// </summary>
public interface ICoreBanking
{
    /// <summary>The client's profile, or null if core banking does not know them.</summary>
    Task<CustomerProfile?> FindCustomerAsync(Guid customerId, CancellationToken cancellationToken);

    /// <summary>The client's recent transactions across all their accounts, newest first.</summary>
    Task<IReadOnlyList<TransactionSnapshot>> ListTransactionsAsync(Guid customerId, CancellationToken cancellationToken);

    /// <summary>One of the client's transactions, or null if it is not theirs or does not exist.</summary>
    Task<TransactionSnapshot?> FindTransactionAsync(Guid customerId, string transactionId, CancellationToken cancellationToken);
}

/// <summary>The client as core banking knows them. Only what the portal shows is included.</summary>
/// <param name="CustomerId">The client's identifier.</param>
/// <param name="FirstName">The name the app greets them by.</param>
public sealed record CustomerProfile(Guid CustomerId, string FirstName);

/// <summary>Stores disputes. One instance per request: changes are saved together by <see cref="SaveAsync"/>.</summary>
public interface IDisputeStore
{
    /// <summary>One of the client's disputes with its timeline, or null if it is not theirs or does not exist.</summary>
    Task<Dispute?> FindAsync(Guid customerId, Guid disputeId, CancellationToken cancellationToken);

    /// <summary>
    /// The dispute the client lodged with this Idempotency-Key, with its timeline, or null. Reads from the database,
    /// not from changes waiting to be saved, so it finds a dispute another request saved first.
    /// </summary>
    Task<Dispute?> FindBySubmissionKeyAsync(Guid customerId, string key, CancellationToken cancellationToken);

    /// <summary>All the client's disputes, newest first, without their timelines.</summary>
    Task<IReadOnlyList<Dispute>> ListAsync(Guid customerId, CancellationToken cancellationToken);

    /// <summary>The client's open disputes, so each transaction can show whether it is already disputed.</summary>
    Task<IReadOnlyList<OpenDispute>> ListOpenAsync(Guid customerId, CancellationToken cancellationToken);

    /// <summary>The next human-friendly reference, such as DSP-2026-000123.</summary>
    Task<string> NextReferenceAsync(DateTimeOffset now, CancellationToken cancellationToken);

    void Add(Dispute dispute);

    /// <summary>
    /// Holds one dispute for a change with an effect outside the database that can't be undone, such as storing a
    /// write-once document: until the hold is committed or disposed, no other change to the dispute can be saved, and
    /// another hold waits. Throws <see cref="DisputeChangedException"/> if the dispute is no longer at
    /// <paramref name="expectedVersion"/>, so a dispute loaded before the hold is known to be current inside it.
    /// </summary>
    Task<IDisputeHold> HoldAsync(Guid disputeId, int expectedVersion, CancellationToken cancellationToken);

    /// <summary>Any dispute with its timeline, for staff, or null if it does not exist.</summary>
    Task<Dispute?> FindForStaffAsync(Guid disputeId, CancellationToken cancellationToken);

    /// <summary>
    /// One member of staff's view of the work, without timelines, at most <paramref name="limit"/> cases per list and
    /// the most urgent first: cases waiting to be picked up, their own cases, credits they may approve (supervisors
    /// only) and questions waiting on clients.
    /// </summary>
    Task<StaffWork> ListWorkAsync(StaffMember staff, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// Gives the agent the next unassigned case (clients in hardship first, then the earliest resolution date) and
    /// saves the claim. Agents claiming at the same moment each get a different case and nobody waits; an appeal is
    /// never given to an agent who decided the dispute before. Null when there is nothing to claim.
    /// </summary>
    Task<Dispute?> ClaimNextAsync(Guid agentId, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>
    /// Open disputes the SLA sweep may need to act on: a question past its answer date, or a decline whose appeal
    /// window may have closed. The sweep decides for each, using the rules.
    /// </summary>
    Task<IReadOnlyList<Dispute>> ListDueForSweepAsync(DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>
    /// Saves every change made in this request, with its audit records, in one transaction.
    /// </summary>
    /// <exception cref="DisputeAlreadyOpenException">Another open dispute on the transaction was saved first.</exception>
    /// <exception cref="DisputeChangedException">Someone else changed the dispute since it was read.</exception>
    /// <exception cref="SubmissionKeyTakenException">Another request with the same Idempotency-Key was saved first.</exception>
    Task SaveAsync(CancellationToken cancellationToken);
}

/// <summary>An open dispute on one of the client's transactions.</summary>
public sealed record OpenDispute(string TransactionId, Guid DisputeId, string Reference);

/// <summary>
/// Where supporting documents are kept: write-once storage (S3 with Object Lock in production). Documents are never
/// changed or deleted through the portal.
/// </summary>
public interface IEvidenceStore
{
    /// <summary>Keeps the document's bytes under its <see cref="EvidenceFile.ObjectKey"/>, locked against change.</summary>
    /// <exception cref="EvidenceStoreUnavailableException">The store did not answer.</exception>
    Task PutAsync(EvidenceFile file, ReadOnlyMemory<byte> content, CancellationToken cancellationToken);

    /// <summary>The document's bytes as stored.</summary>
    /// <exception cref="EvidenceStoreUnavailableException">The store did not answer.</exception>
    Task<byte[]> GetAsync(EvidenceFile file, CancellationToken cancellationToken);
}

/// <summary>Checks a document for malware before it is kept.</summary>
public interface IMalwareScanner
{
    /// <exception cref="MalwareScannerUnavailableException">The scanner did not answer; nothing is kept unscanned.</exception>
    Task<MalwareVerdict> ScanAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken);
}

/// <summary>What the scan found.</summary>
/// <param name="Scan">Clean, or not scanned where no scanner is configured.</param>
/// <param name="Threat">The scanner's name for what it found, when the document is not clean; never shown to the client.</param>
public sealed record MalwareVerdict(MalwareScan? Scan, string? Threat = null)
{
    public static MalwareVerdict Clean { get; } = new(MalwareScan.Clean);

    public static MalwareVerdict NotScanned { get; } = new(MalwareScan.NotScanned);

    public static MalwareVerdict Infected(string threat) => new(null, threat);

    public bool IsInfected => Scan is null;
}

/// <summary>A dispute held by <see cref="IDisputeStore.HoldAsync"/>. Disposing it without committing releases it unchanged.</summary>
public interface IDisputeHold : IAsyncDisposable
{
    /// <summary>Keeps what was saved during the hold and releases the dispute.</summary>
    Task CommitAsync(CancellationToken cancellationToken);
}
