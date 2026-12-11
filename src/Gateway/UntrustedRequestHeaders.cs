using Yarp.ReverseProxy.Transforms;

namespace DisputePortal.Gateway;

/// <summary>
/// Removes request headers that only a trusted proxy may write before a request is forwarded. Frameworks, logging and
/// rate limiters behind the gateway read them as the caller's real address, the host or scheme that was used, or a
/// method or path to run instead. A caller on the internet who could set them could hide their address, poison logs
/// or links, or turn a GET into a DELETE.
/// </summary>
/// <remarks>
/// The standard X-Forwarded-For, -Host, -Proto and -Prefix headers, and Forwarded, are not listed: the proxy
/// overwrites or removes those itself, and a test proves it. This list is a deny list of the names in common use. An
/// allow list of the headers the API needs would be stricter, but every new header (Idempotency-Key, for example)
/// would then need a gateway release, and a missing entry only shows up at runtime. That trade becomes worth it once
/// sign-in moves to the gateway and the set of API headers settles.
/// </remarks>
internal static class UntrustedRequestHeaders
{
    private static readonly string[] Names =
    [
        // Claims about the caller's address.
        "X-Real-IP", "X-Client-IP", "True-Client-IP", "CF-Connecting-IP", "Fastly-Client-IP", "X-Cluster-Client-IP",

        // What ASP.NET Core's forwarded-headers middleware writes after it has trusted a proxy. Sent by a caller,
        // they would read as the original values from before that step.
        "X-Original-For", "X-Original-Host", "X-Original-Proto", "X-Original-Prefix",

        // Claims about the host, port or scheme the caller used.
        "X-Forwarded-Server", "X-Forwarded-Port", "X-Forwarded-Scheme", "X-Host",

        // Instructions to run a different path or method than the one requested.
        "X-Original-URL", "X-Rewrite-URL", "X-HTTP-Method-Override", "X-HTTP-Method", "X-Method-Override",
    ];

    public static IReverseProxyBuilder RemoveUntrustedRequestHeaders(this IReverseProxyBuilder proxy) =>
        proxy.AddTransforms(context =>
        {
            foreach (var name in Names)
            {
                context.AddRequestHeaderRemove(name);
            }
        });
}
