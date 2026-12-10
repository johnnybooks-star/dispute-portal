namespace DisputePortal.Gateway;

/// <summary>
/// Adds browser security headers to every response the gateway produces, including responses proxied from internal
/// services, and removes headers that reveal server software. Keeping this in one place means no service can forget it.
/// (Requests rejected by host filtering are answered before this middleware runs; that response carries no content.)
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

            // API responses can contain personal data, so browsers and shared caches must not store them unless the
            // service explicitly says otherwise.
            if (context.Request.Path.StartsWithSegments("/api") && !headers.ContainsKey("Cache-Control"))
            {
                headers.CacheControl = "no-store";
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
