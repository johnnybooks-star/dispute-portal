using DisputePortal.Disputes.Domain;

namespace DisputePortal.Disputes.Application;

/// <summary>What one run of the sweep did.</summary>
/// <param name="QuestionsExpired">Disputes declined because the client didn't answer by the date given.</param>
/// <param name="Closed">Declined disputes closed because they can no longer be appealed.</param>
public sealed record SweepResult(int QuestionsExpired, int Closed);

/// <summary>
/// The time-based steps nobody presses a button for. A question not answered by its date ends in a decline with the
/// reasons and next steps; a decline that can no longer be appealed is closed with the ombud's details. Both go
/// through the domain, so they are recorded, audited and announced like any other change.
/// </summary>
public sealed class SlaSweep(IDisputeStore store, DisputePolicy policy, TimeProvider clock)
{
    public async Task<SweepResult> RunAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var expired = 0;
        var closed = 0;

        foreach (var dispute in await store.ListDueForSweepAsync(now, cancellationToken))
        {
            if (dispute.Status == DisputeStatus.AwaitingClientInfo && dispute.ClientInfoDueAt < now)
            {
                dispute.ExpireInformationRequest(policy, now);
                expired++;
            }
            else if (dispute is { Status: DisputeStatus.Declined, DeclinedAt: { } declinedAt }
                && (dispute.AppealedAt is not null || SouthAfricanCalendar.DateOf(now) > policy.LastDayToAppeal(declinedAt)))
            {
                dispute.CloseAfterAppealWindow(policy, now);
                closed++;
            }
        }

        await store.SaveAsync(cancellationToken);
        return new SweepResult(expired, closed);
    }
}
