using Microsoft.AspNetCore.StaticFiles;

namespace DisputePortal.Gateway;

/// <summary>
/// Serves the React app built by Vite (copied into wwwroot by the Dockerfile) and sets caching rules for it.
/// </summary>
internal static class WebAppHosting
{
    private static readonly StaticFileOptions Options = new()
    {
        OnPrepareResponse = context =>
        {
            // Vite puts content-hashed files under /assets: a changed file gets a new name, so browsers and CDNs can
            // keep them for a year. Everything else, including index.html, must be revalidated on every load so a new
            // release is picked up immediately.
            context.Context.Response.Headers.CacheControl = context.Context.Request.Path.StartsWithSegments("/assets")
                ? "public, max-age=31536000, immutable"
                : "no-cache";
        },
    };

    public static WebApplication UseWebAppStaticFiles(this WebApplication app)
    {
        app.UseStaticFiles(Options);
        return app;
    }

    /// <summary>
    /// Returns index.html for client-side routes such as /disputes/123, so the React router can handle them.
    /// Paths that look like files (for example /assets/missing.js) are not matched and return 404 instead.
    /// </summary>
    public static WebApplication MapWebAppFallback(this WebApplication app)
    {
        app.MapFallbackToFile("index.html", Options);
        return app;
    }
}
