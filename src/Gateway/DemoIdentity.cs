using Yarp.ReverseProxy.Transforms;

namespace DisputePortal.Gateway;

/// <summary>
/// Tells the API which client is making the request. The browser can never choose: any X-Customer-Id it sends is
/// removed on every route, and only the gateway adds one.
/// </summary>
/// <remarks>
/// Until sign-in is built, the demo signs everyone in as one fictional client, configured in
/// <c>DemoIdentity:CustomerId</c>. With sign-in, the same header is set from the authenticated session instead (the
/// backend-for-frontend pattern), and nothing behind the gateway changes. Without the setting, no identity is sent and
/// the API answers 401.
/// </remarks>
internal static class DemoIdentity
{
    public const string Header = "X-Customer-Id";

    public static IReverseProxyBuilder AddCustomerIdentity(this IReverseProxyBuilder proxy, IConfiguration configuration)
    {
        var customerId = configuration["DemoIdentity:CustomerId"];
        if (customerId is not null && !Guid.TryParse(customerId, out _))
        {
            throw new InvalidOperationException("DemoIdentity:CustomerId must be a GUID.");
        }

        return proxy.AddTransforms(context =>
        {
            context.AddRequestHeaderRemove(Header);
            if (customerId is not null)
            {
                context.AddRequestHeader(Header, customerId, append: false);
            }
        });
    }
}
