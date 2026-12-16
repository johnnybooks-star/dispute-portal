using Microsoft.AspNetCore.HttpOverrides;

namespace DisputePortal.Gateway;

/// <summary>
/// Behind a load balancer, every connection comes from the load balancer, so the caller's real address is only in
/// the X-Forwarded-For header it adds. That header is believed only when the connection comes from a network listed
/// in <c>TrustedProxies:Networks</c> (for example the VPC range the AWS load balancer runs in). With none listed,
/// which is the default, nothing a caller writes in it is believed, so a caller can't pick a new address to get a new
/// rate-limit budget.
/// </summary>
internal static class TrustedProxies
{
    /// <summary>
    /// Whether any proxy network is trusted. The middleware is only added then: it believes the header on a connection
    /// with no known address, so with nothing configured it is left out entirely rather than trusted to do nothing.
    /// </summary>
    public static bool AnyConfigured(IConfiguration configuration) =>
        configuration.GetSection("TrustedProxies:Networks").Get<string[]>() is { Length: > 0 };

    public static IServiceCollection AddTrustedProxies(this IServiceCollection services, IConfiguration configuration)
    {
        var networks = configuration.GetSection("TrustedProxies:Networks").Get<string[]>() ?? [];

        return services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor;
            options.ForwardLimit = 1;
            options.KnownProxies.Clear();
            options.KnownIPNetworks.Clear();
            foreach (var network in networks)
            {
                options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
            }
        });
    }
}
