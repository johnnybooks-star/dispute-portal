using Microsoft.AspNetCore.HostFiltering;

namespace DisputePortal.Gateway;

/// <summary>
/// Adds browser security headers to every response the gateway produces, including responses proxied from internal
/// services and requests rejected for an unknown host name, and removes headers that reveal server software. Keeping
/// this in one place means no service can forget it.
/// </summary>
internal sealed class SecurityHeadersMiddleware(RequestDelegate next, IWebHostEnvironment environment)
{
    // Only our own origin may supply scripts, styles, images and API calls. No inline scripts or styles are allowed,
    // which blocks most cross-site scripting, and frame-ancestors 'none' stops other sites framing the app (clickjacking).
    private const string ContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self'; " +
        "frame-ancestors 'none'; base-uri 'self'; form-action 'self'";

    // Browsers must use HTTPS for two years. Browsers ignore this header on plain HTTP, and it is left out in
    // Development so a developer's browser is not locked into HTTPS for every localhost project.
    private const string StrictTransportSecurity = "max-age=63072000; includeSubDomains; preload";

    public Task InvokeAsync(HttpContext context)
    {
        // OnStarting runs just before the headers are sent, after a proxied response has copied its own headers,
        // so these values always win.
        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            headers.ContentSecurityPolicy = ContentSecurityPolicy;
            headers.XContentTypeOptions = "nosniff";
            headers["Referrer-Policy"] = "no-referrer";
            headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
            headers["Cross-Origin-Opener-Policy"] = "same-origin";
            headers.Remove("Server");
            headers.Remove("X-Powered-By");

            // API responses can contain personal data, so browsers and shared caches must never store them. This
            // overrides whatever a service sends: one misconfigured service must not be able to make a client's
            // disputes cacheable by a shared proxy.
            if (context.Request.Path.StartsWithSegments("/api"))
            {
                headers.CacheControl = "no-store";
                headers.Remove("Expires");
                headers.Remove("Pragma");
            }

            if (!environment.IsDevelopment())
            {
                headers.StrictTransportSecurity = StrictTransportSecurity;
            }

            return Task.CompletedTask;
        });

        return next(context);
    }
}

internal static class SecurityHeaders
{
    public static WebApplicationBuilder AddSecurityHeaders(this WebApplicationBuilder builder)
    {
        // Start-up filters wrap the pipeline in the order they were registered, the first one outermost. The
        // framework's host filtering is one of them, registered when the builder was created, so inserting this one
        // ahead of it gives even a rejected host name the headers. Added with UseMiddleware, it would run too late.
        builder.Services.Insert(0, ServiceDescriptor.Singleton<IStartupFilter, StartupFilter>());

        // The framework's rejection is an HTML page explaining the problem. An empty 400 tells a caller enough.
        builder.Services.Configure<HostFilteringOptions>(options => options.IncludeFailureMessage = false);

        return builder;
    }

    private sealed class StartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.UseMiddleware<SecurityHeadersMiddleware>();
            next(app);
        };
    }
}
