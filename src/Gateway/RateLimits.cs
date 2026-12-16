using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace DisputePortal.Gateway;

/// <summary>
/// Limits how often one client can call the API: the smallest budget for lodging a dispute, a small one for other
/// changes, and a larger one for reads. Every change
/// writes timeline and audit rows that are never deleted, so without a limit one client, or a bug in a client, could
/// flood them. The web app's own files are not limited.
/// </summary>
/// <remarks>
/// A client is the signed-in user, else the demo client, else the caller's IP address. With Valkey configured, every
/// gateway shares one budget per client (<see cref="SharedWindowRateLimiter"/>); without it, or while it is down, each
/// gateway counts on its own, so the limit per client is as many times higher as there are gateways, which is still
/// a guard against floods.
/// </remarks>
internal static class RateLimits
{
    public static IServiceCollection AddClientRateLimits(this IServiceCollection services, IConfiguration configuration)
    {
        var changesPerMinute = configuration.GetValue("RateLimits:ChangesPerMinute", 30);
        var readsPerMinute = configuration.GetValue("RateLimits:ReadsPerMinute", 300);
        var lodgingsPerMinute = configuration.GetValue("RateLimits:LodgingsPerMinute", 10);
        var customerId = configuration["DemoIdentity:CustomerId"];

        return services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http =>
            {
                if (!http.Request.Path.StartsWithSegments("/api"))
                {
                    return RateLimitPartition.GetNoLimiter("web-app");
                }

                // RemoteIpAddress is the caller's address, or the address a trusted proxy reported (see
                // TrustedProxies); a header the caller writes is never believed on its own.
                // The signed-in user, else the demo client, else the caller's address.
                var client = http.User.FindFirst(SignIn.CustomerIdClaim)?.Value
                    ?? http.User.FindFirst(SignIn.StaffIdClaim)?.Value
                    ?? customerId
                    ?? http.Connection.RemoteIpAddress?.ToString()
                    ?? "unknown";
                var isChange = !(HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method));
                var isLodging = HttpMethods.IsPost(http.Request.Method)
                    && http.Request.Path.Equals("/api/v1/disputes", StringComparison.OrdinalIgnoreCase);
                var (kind, limit) = isLodging ? ("lodge", lodgingsPerMinute)
                    : isChange ? ("change", changesPerMinute)
                    : ("read", readsPerMinute);

                // A sliding window: a fixed window would let a client spend a whole budget at the end of one minute and
                // another at the start of the next.
                var partition = $"{kind}:{client}";
                var valkey = http.RequestServices.GetService<StackExchange.Redis.IConnectionMultiplexer>();
                if (valkey is null)
                {
                    return RateLimitPartition.GetSlidingWindowLimiter(partition, _ => Local(limit));
                }

                return RateLimitPartition.Get(partition, key => new SharedWindowRateLimiter(
                    valkey.GetDatabase(),
                    $"{Valkey.KeyPrefix}rate:{key}",
                    limit,
                    TimeSpan.FromMinutes(1),
                    new SlidingWindowRateLimiter(Local(limit)),
                    http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System,
                    http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger<SharedWindowRateLimiter>()));
            });

            // Six ten-second segments per minute, with no queue: a request is allowed or refused at once.
            static SlidingWindowRateLimiterOptions Local(int limit) => new()
            {
                PermitLimit = limit,
                Window = TimeSpan.FromMinutes(1),
                SegmentsPerWindow = 6,
                QueueLimit = 0,
            };

            options.OnRejected = async (context, cancellationToken) =>
            {
                var retryAfter = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) ? wait : TimeSpan.FromMinutes(1);
                context.HttpContext.Response.Headers.RetryAfter =
                    Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);

                await Results.Problem(
                        title: "Just a moment, please",
                        detail: "We're getting a lot of requests right now. Please wait a moment and try again.",
                        statusCode: StatusCodes.Status429TooManyRequests)
                    .ExecuteAsync(context.HttpContext);
            };
        });
    }
}
