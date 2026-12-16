using System.Globalization;
using System.Threading.RateLimiting;
using StackExchange.Redis;

namespace DisputePortal.Gateway;

/// <summary>
/// One client's budget counted in Valkey, so every gateway shares it: a sliding window estimated from this minute's
/// count and the last minute's, weighted by how much of the last minute still falls inside the window. Checking and
/// counting are one Lua script, so two gateways can never both take the last permit.
/// </summary>
/// <remarks>
/// If Valkey doesn't answer within <see cref="Timeout"/>, the request is counted by this gateway's own sliding window
/// instead: limits stay in force, only less exact across gateways, and a Valkey outage never lets a flood through or
/// slows clients down.
/// </remarks>
internal sealed partial class SharedWindowRateLimiter(
    IDatabase valkey, string key, int permitLimit, TimeSpan window, RateLimiter fallback, TimeProvider clock, ILogger logger)
    : RateLimiter
{
    public static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(200);

    // KEYS[1] this window's counter, KEYS[2] the last one's. ARGV: limit, window in ms, ms elapsed in this window.
    // Returns 1 when the request is allowed (and counted), otherwise the ms until a permit frees up.
    private const string Script = """
        local current = tonumber(redis.call('GET', KEYS[1]) or '0')
        local previous = tonumber(redis.call('GET', KEYS[2]) or '0')
        local limit = tonumber(ARGV[1])
        local window = tonumber(ARGV[2])
        local elapsed = tonumber(ARGV[3])
        local estimate = previous * ((window - elapsed) / window) + current
        if estimate + 1 > limit then
          return -(window - elapsed)
        end
        redis.call('INCR', KEYS[1])
        redis.call('PEXPIRE', KEYS[1], window * 2)
        return 1
        """;

    public override TimeSpan? IdleDuration => fallback.IdleDuration;

    public override RateLimiterStatistics? GetStatistics() => fallback.GetStatistics();

    /// <summary>Never decided without Valkey's answer, so the middleware goes on to <see cref="AcquireAsyncCore"/>.</summary>
    protected override RateLimitLease AttemptAcquireCore(int permitCount) => Lease.Pending;

    protected override async ValueTask<RateLimitLease> AcquireAsyncCore(int permitCount, CancellationToken cancellationToken)
    {
        var windowMs = (long)window.TotalMilliseconds;
        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        var index = now / windowMs;
        try
        {
            var result = (long)await valkey.ScriptEvaluateAsync(
                Script,
                [$"{key}:{index.ToString(CultureInfo.InvariantCulture)}", $"{key}:{(index - 1).ToString(CultureInfo.InvariantCulture)}"],
                [permitLimit, windowMs, now % windowMs]).WaitAsync(Timeout, cancellationToken);
            return result == 1 ? Lease.Allowed : Lease.Refused(TimeSpan.FromMilliseconds(-result));
        }
        catch (Exception e) when (e is RedisException or TimeoutException)
        {
            LogFallback(logger, e.GetType().Name);
            return await fallback.AcquireAsync(permitCount, cancellationToken);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            fallback.Dispose();
        }

        base.Dispose(disposing);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Valkey did not answer the rate-limit check ({Reason}); this gateway is counting on its own")]
    private static partial void LogFallback(ILogger logger, string reason);

    private sealed class Lease(bool acquired, TimeSpan? retryAfter) : RateLimitLease
    {
        public static readonly Lease Allowed = new(true, null);
        public static readonly Lease Pending = new(false, null);

        public override bool IsAcquired => acquired;

        public override IEnumerable<string> MetadataNames => retryAfter is null ? [] : [MetadataName.RetryAfter.Name];

        public static Lease Refused(TimeSpan retryAfter) => new(false, retryAfter);

        public override bool TryGetMetadata(string metadataName, out object? metadata)
        {
            metadata = retryAfter;
            return retryAfter is not null && metadataName == MetadataName.RetryAfter.Name;
        }
    }
}
