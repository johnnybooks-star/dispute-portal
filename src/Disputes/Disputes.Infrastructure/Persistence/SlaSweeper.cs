using DisputePortal.Disputes.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DisputePortal.Disputes.Infrastructure.Persistence;

/// <summary>Settings for the SLA sweeper.</summary>
public sealed class SlaSweeperOptions
{
    public const string Section = "SlaSweeper";

    /// <summary>Whether this instance runs the sweep at all. Every instance may; only one sweeps at a time.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>How often to look for overdue work.</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromMinutes(1);
}

/// <summary>
/// Runs <see cref="SlaSweep"/> on a timer in the API. Every instance runs the timer, but each run first takes a
/// PostgreSQL advisory lock without waiting, so only one instance sweeps at a time and the others skip that round. It
/// runs in the API, not the worker, because the worker's login can only read and mark the outbox, by design.
/// </summary>
internal sealed partial class SlaSweeper(IServiceScopeFactory scopes, SlaSweeperOptions options, TimeProvider clock, ILogger<SlaSweeper> logger)
    : BackgroundService
{
    // pg_advisory_lock key for "one sweeper at a time": the bytes of "sweeping" read as a number.
    private const long SweepLockKey = 0x7377656570696E67;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.Interval, clock);
        do
        {
            try
            {
                await SweepOnceAsync(stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // A failed round is tried again on the next tick; nothing it changed was saved.
                SweepFailed(logger, exception);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task SweepOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DisputesDbContext>();

        // The lock belongs to the connection, so the connection is held open for the whole round.
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            var locked = await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_lock({SweepLockKey}) AS \"Value\"")
                .SingleAsync(cancellationToken);
            if (!locked)
            {
                return;
            }

            try
            {
                var result = await scope.ServiceProvider.GetRequiredService<SlaSweep>().RunAsync(cancellationToken);
                if (result.QuestionsExpired + result.Closed > 0)
                {
                    Swept(logger, result.QuestionsExpired, result.Closed);
                }
            }
            finally
            {
                await db.Database.SqlQuery<bool>($"SELECT pg_advisory_unlock({SweepLockKey}) AS \"Value\"")
                    .SingleAsync(CancellationToken.None);
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "SLA sweep: {Expired} unanswered question(s) declined, {Closed} dispute(s) closed")]
    private static partial void Swept(ILogger logger, int expired, int closed);

    [LoggerMessage(Level = LogLevel.Error, Message = "SLA sweep failed; it will run again on the next tick")]
    private static partial void SweepFailed(ILogger logger, Exception exception);
}
