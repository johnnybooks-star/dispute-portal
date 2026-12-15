using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace DisputePortal.Gateway;

/// <summary>
/// Limits how often one client can call the API: a small budget for changes, a larger one for reads. Every change
/// writes timeline and audit rows that are never deleted, so without a limit one client, or a bug in a client, could
/// flood them. The web app's own files are not limited.
/// </summary>
/// <remarks>
/// A client is the signed-in customer when the gateway knows one (today the demo client; with sign-in, the session),
/// and otherwise the caller's IP address. Each instance of the gateway counts on its own; with several instances,
/// the limit per client is that many times higher, which is acceptable for a guard against floods. A shared counter
/// in Valkey would make it exact.
/// </remarks>
internal static class RateLimits
{
    public static IServiceCollection AddClientRateLimits(this IServiceCollection services, IConfiguration configuration)
    {
        var changesPerMinute = configuration.GetValue("RateLimits:ChangesPerMinute", 30);
        var readsPerMinute = configuration.GetValue("RateLimits:ReadsPerMinute", 300);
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

                var client = customerId ?? http.Connection.RemoteIpAddress?.ToString() ?? "unknown";
                var isChange = !(HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method));
                var limit = isChange ? changesPerMinute : readsPerMinute;

                return RateLimitPartition.GetFixedWindowLimiter($"{(isChange ? "change" : "read")}:{client}", _ =>
                    new FixedWindowRateLimiterOptions { PermitLimit = limit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
            });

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
