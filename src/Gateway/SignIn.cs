using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;

namespace DisputePortal.Gateway;

/// <summary>
/// Sign-in through the gateway as a backend for frontend (BFF). The gateway runs the OpenID Connect code flow with
/// PKCE against the bank's identity provider as a confidential client, keeps the result in an encrypted session
/// cookie, and never gives the browser a token. Everything behind the gateway keeps receiving the same identity
/// headers as before (see <see cref="DemoIdentity"/>), now taken from the signed-in user.
/// </summary>
/// <remarks>
/// <para>
/// Turned on by <c>SignIn:Authority</c>. It cannot be combined with the demo identity: the gateway refuses to start,
/// so a deployment can never be both signed in and open to anyone.
/// </para>
/// <para>
/// The user's claims come from the ID token: <c>customer_id</c> for a client, <c>staff_id</c> and <c>staff_role</c>
/// for staff, and <c>given_name</c>. The identity provider is the source of truth for who is staff and what their
/// role is.
/// </para>
/// </remarks>
internal static class SignIn
{
    public const string CustomerIdClaim = "customer_id";
    public const string StaffIdClaim = "staff_id";
    public const string StaffRoleClaim = "staff_role";
    public const string FirstNameClaim = "given_name";

    /// <summary>A random id for this session, so signing out can prove it came from this app (see the logout endpoint).</summary>
    public const string SessionClaim = "session";

    /// <summary>The header the web app sends with every change. A page on another site cannot add it.</summary>
    public const string AppHeader = "X-Requested-With";
    public const string AppHeaderValue = "dispute-portal";

    private const string SessionCookie = "__Host-dispute-portal-session";
    private const string IdTokenName = "id_token";

    public static bool IsEnabled(IConfiguration configuration) =>
        !string.IsNullOrWhiteSpace(configuration["SignIn:Authority"]);

    public static WebApplicationBuilder AddSignIn(this WebApplicationBuilder builder)
    {
        var configuration = builder.Configuration;
        if (!IsEnabled(configuration))
        {
            return builder;
        }

        if (configuration["DemoIdentity:CustomerId"] is not null || configuration.GetSection("DemoIdentity:Staff").GetChildren().Any())
        {
            throw new InvalidOperationException(
                "SignIn and the demo identity are both configured. Remove DemoIdentity when sign-in is on, so nobody can act as someone else.");
        }

        string Required(string key) => configuration[key] is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"{key} is required when sign-in is on.");

        // Session cookies are encrypted with data protection keys. Several gateway instances must share them, or a
        // session made on one is refused by the next; set a shared directory (a mounted volume) in that case.
        var keys = builder.Services.AddDataProtection().SetApplicationName("dispute-portal-gateway");
        if (configuration["DataProtection:KeyDirectory"] is { Length: > 0 } directory)
        {
            keys.PersistKeysToFileSystem(new DirectoryInfo(directory));
        }

        builder.Services
            .AddAuthentication(options =>
            {
                options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = OpenIdConnectDefaults.AuthenticationScheme;
            })
            .AddCookie(options =>
            {
                // __Host- means: this host only, path /, and only over HTTPS (browsers treat localhost as secure).
                options.Cookie.Name = SessionCookie;
                options.Cookie.HttpOnly = true;
                options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                options.Cookie.Path = "/";

                // Lax, not Strict: the first page after signing in arrives through the identity provider's redirect,
                // and a Strict cookie would not be sent with it. Cross-site changes are stopped by the app header.
                options.Cookie.SameSite = SameSiteMode.Lax;

                // A banking session ends after 15 minutes without use.
                options.ExpireTimeSpan = TimeSpan.FromMinutes(15);
                options.SlidingExpiration = true;

                // An expired session on an API call is a 401 for the app to handle, never a redirect it can't follow.
                options.Events.OnRedirectToLogin = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                };
            })
            .AddOpenIdConnect(options =>
            {
                options.Authority = Required("SignIn:Authority");
                options.ClientId = Required("SignIn:ClientId");
                options.ClientSecret = Required("SignIn:ClientSecret");

                // In compose the gateway reaches the identity provider by its container name, while browsers use
                // localhost; the metadata address is the container one, the issuer stays the public one.
                if (configuration["SignIn:MetadataAddress"] is { Length: > 0 } metadata)
                {
                    options.MetadataAddress = metadata;
                }

                options.RequireHttpsMetadata = configuration.GetValue("SignIn:RequireHttpsMetadata", defaultValue: true);
                options.ResponseType = "code";

                // The code comes back in the address of an ordinary redirect, not a self-submitting form: the
                // standard for the code flow, it works with Lax cookies, and the code is useless without PKCE's
                // verifier and the client secret, which never leave the gateway.
                options.ResponseMode = "query";
                options.UsePkce = true;
                options.Scope.Clear();
                options.Scope.Add("openid");
                options.Scope.Add("profile");
                options.CallbackPath = "/auth/callback";
                options.SignedOutCallbackPath = "/auth/signed-out";
                options.SignedOutRedirectUri = "/";

                // No access or refresh token is kept: nothing behind the gateway needs one. Only the ID token is kept,
                // encrypted in the session cookie, as the hint that lets the identity provider end its own session on
                // sign-out without asking again (see OnTokenValidated).
                options.SaveTokens = false;
                options.MapInboundClaims = false;
                options.GetClaimsFromUserInfoEndpoint = false;
                options.TokenValidationParameters.NameClaimType = FirstNameClaim;

                options.Events.OnTokenValidated = context =>
                {
                    var session = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
                    ((ClaimsIdentity)context.Principal!.Identity!).AddClaim(new Claim(SessionClaim, session));
                    // In the code flow the ID token comes from the token endpoint, not the authorization response.
                    if ((context.TokenEndpointResponse?.IdToken ?? context.ProtocolMessage.IdToken) is { Length: > 0 } idToken)
                    {
                        context.Properties!.StoreTokens([new AuthenticationToken { Name = IdTokenName, Value = idToken }]);
                    }

                    return Task.CompletedTask;
                };

                // Signing out tells the identity provider which client and session it is, so it ends its own session
                // and sends the person straight back instead of asking them to confirm. The handler adds the stored
                // ID token as the hint; the client id is added here.
                options.Events.OnRedirectToIdentityProviderForSignOut = context =>
                {
                    context.ProtocolMessage.ClientId = context.Options.ClientId;
                    return Task.CompletedTask;
                };
            });

        return builder;
    }

    public static IApplicationBuilder UseSignIn(this WebApplication app)
    {
        if (IsEnabled(app.Configuration))
        {
            app.UseAuthentication();
            app.Use(RequireAppHeaderOnChanges);
        }

        return app;
    }

    public static IEndpointRouteBuilder MapSignInEndpoints(this IEndpointRouteBuilder app, IConfiguration configuration)
    {
        var enabled = IsEnabled(configuration);

        // What the web app needs to know: demo or signed in, who, and how to sign out.
        app.MapGet("/auth/me", (HttpContext http) =>
        {
            if (!enabled)
            {
                return Results.Json(new { mode = "demo" });
            }

            var user = http.User;
            if (user.Identity?.IsAuthenticated != true)
            {
                return Results.Json(new { mode = "signIn", signedIn = false });
            }

            return Results.Json(new
            {
                mode = "signIn",
                signedIn = true,
                firstName = user.FindFirstValue(FirstNameClaim),
                kind = user.FindFirstValue(StaffIdClaim) is not null ? "staff" : "client",
                role = user.FindFirstValue(StaffRoleClaim),
                signOutUrl = $"/auth/logout?session={Uri.EscapeDataString(user.FindFirstValue(SessionClaim) ?? string.Empty)}",
            });
        });

        if (!enabled)
        {
            return app;
        }

        app.MapGet("/auth/login", (HttpContext http, string? returnUrl) =>
            IsLocal(returnUrl ?? "/")
                ? Results.Challenge(new AuthenticationProperties { RedirectUri = returnUrl ?? "/" })
                : Results.Problem(title: "That address isn't part of this site", statusCode: StatusCodes.Status400BadRequest));

        // Signing out is a link, so it carries this session's own id: another site can't know it, so it can't sign
        // anyone out. The identity provider's session ends too.
        app.MapGet("/auth/logout", (HttpContext http, string? session) =>
        {
            var current = http.User.FindFirstValue(SessionClaim);
            if (current is null || session is null
                || !CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(current), System.Text.Encoding.UTF8.GetBytes(session)))
            {
                return Results.Problem(title: "Please sign out from the app", statusCode: StatusCodes.Status400BadRequest);
            }

            return Results.SignOut(
                new AuthenticationProperties { RedirectUri = "/" },
                [CookieAuthenticationDefaults.AuthenticationScheme, OpenIdConnectDefaults.AuthenticationScheme]);
        });

        return app;
    }

    /// <summary>A path on this site: starts with one slash, not two, and not a backslash some browsers treat as one.</summary>
    internal static bool IsLocal(string url) =>
        url.StartsWith('/') && (url.Length == 1 || (url[1] != '/' && url[1] != '\\'));

    /// <summary>
    /// Refuses a change (anything but GET, HEAD or OPTIONS) to the API or the sign-in endpoints without the app's own
    /// header. A form or script on another site can send the cookie but cannot add a custom header without a CORS
    /// preflight, which the gateway never allows, so this stops cross-site request forgery.
    /// </summary>
    private static async Task RequireAppHeaderOnChanges(HttpContext http, RequestDelegate next)
    {
        var request = http.Request;
        var change = !(HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) || HttpMethods.IsOptions(request.Method));
        var protectedPath = request.Path.StartsWithSegments("/api") || request.Path.StartsWithSegments("/auth");
        if (change && protectedPath && request.Headers[AppHeader] != AppHeaderValue)
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            await Results.Problem(
                title: "Please use the app",
                detail: "This change didn't come from the Dispute Portal app, so it was not made.",
                statusCode: StatusCodes.Status403Forbidden).ExecuteAsync(http);
            return;
        }

        await next(http);
    }
}
