using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace DisputePortal.Gateway.Tests;

/// <summary>
/// Sign-in through the gateway as a backend for frontend: the browser holds only a session cookie, the gateway turns
/// the signed-in user into the identity headers the API trusts, and a change must carry a header a cross-site page
/// cannot send.
/// </summary>
public sealed class SignInTests
{
    private const string Client = "0193f1a2-5a1e-7000-8000-00000000d001";
    private const string Staff = "0193f1a2-5a1e-7000-8000-00000000b001";
    private const string Victim = "0193f1a2-0000-7000-8000-00000000beef";
    private const string IdentityProvider = "https://id.example.test/realms/disputes";

    private static Dictionary<string, string> SignInSettings => new()
    {
        ["SignIn:Authority"] = IdentityProvider,
        ["SignIn:ClientId"] = "dispute-portal",
        ["SignIn:ClientSecret"] = "test-only-not-a-secret",
    };

    [Fact]
    public async Task Sign_in_and_the_demo_identity_cannot_be_turned_on_together()
    {
        await using var gateway = new GatewayFactory { DemoCustomerId = Client, Settings = SignInSettings };

        Should.Throw<InvalidOperationException>(() => gateway.CreateClient()).Message.ShouldContain("demo identity");
    }

    [Fact]
    public async Task Signing_in_starts_the_code_flow_with_pkce_and_only_returns_to_this_site()
    {
        await using var gateway = SignedInGateway(user: null);
        var browser = gateway.CreateClient(new() { AllowAutoRedirect = false });

        var start = await browser.GetAsync(new Uri("/auth/login?returnUrl=%2F%23%2Fstaff", UriKind.Relative), Token);
        start.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var location = start.Headers.Location!.ToString();
        location.ShouldStartWith($"{IdentityProvider}/protocol/openid-connect/auth");
        location.ShouldContain("response_type=code");
        location.ShouldContain("code_challenge_method=S256");

        var elsewhere = await browser.GetAsync(new Uri("/auth/login?returnUrl=https%3A%2F%2Fevil.example", UriKind.Relative), Token);
        elsewhere.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task The_session_cookie_is_host_only_http_only_secure_and_lax()
    {
        await using var gateway = SignedInGateway(user: null);
        _ = gateway.CreateClient();

        var cookie = gateway.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme).Cookie;
        cookie.Name.ShouldStartWith("__Host-");
        cookie.HttpOnly.ShouldBeTrue();
        cookie.SecurePolicy.ShouldBe(CookieSecurePolicy.Always);
        cookie.SameSite.ShouldBe(SameSiteMode.Lax);
        cookie.Path.ShouldBe("/");
    }

    [Fact]
    public async Task A_signed_in_client_reaches_the_api_as_themselves_whatever_the_browser_sends()
    {
        await using var api = await FakeApi.StartAsync();
        await using var gateway = SignedInGateway(new() { ["customer_id"] = Client, ["given_name"] = "Thandiwe" }, api.Address);

        using var request = new HttpRequestMessage(HttpMethod.Get, FakeApi.HeadersPath);
        request.Headers.Add("X-Customer-Id", Victim);
        request.Headers.Add("X-Staff-Id", Staff);
        request.Headers.Add("X-Staff-Role", "Supervisor");
        var headers = await ReadHeadersAsync(gateway, request);

        headers["x-customer-id"].ShouldBe(Client);
        headers.ShouldNotContainKey("x-staff-id");
        headers.ShouldNotContainKey("x-staff-role");
    }

    [Fact]
    public async Task Signed_in_staff_reach_the_staff_area_with_their_role_and_a_persona_is_ignored()
    {
        await using var api = await FakeApi.StartAsync();
        await using var gateway = SignedInGateway(
            new() { ["staff_id"] = Staff, ["staff_role"] = "Supervisor", ["given_name"] = "Johan" }, api.Address);

        using var request = new HttpRequestMessage(HttpMethod.Get, FakeApi.StaffHeadersPath);
        request.Headers.Add("X-Demo-Persona", "lerato");
        var headers = await ReadHeadersAsync(gateway, request);

        headers["x-staff-id"].ShouldBe(Staff);
        headers["x-staff-role"].ShouldBe("Supervisor");
        headers["x-staff-name"].ShouldBe("Johan");
        headers.ShouldNotContainKey("x-customer-id");
    }

    [Fact]
    public async Task A_staff_role_the_api_does_not_know_signs_nobody_in()
    {
        await using var api = await FakeApi.StartAsync();
        await using var gateway = SignedInGateway(new() { ["staff_id"] = Staff, ["staff_role"] = "Admin" }, api.Address);

        var headers = await ReadHeadersAsync(gateway, new HttpRequestMessage(HttpMethod.Get, FakeApi.StaffHeadersPath));

        headers.ShouldNotContainKey("x-staff-id");
    }

    [Fact]
    public async Task A_change_without_the_app_s_own_header_is_refused_so_another_site_cannot_make_one()
    {
        await using var api = await FakeApi.StartAsync();
        await using var gateway = SignedInGateway(new() { ["customer_id"] = Client }, api.Address);
        var browser = gateway.CreateClient();

        var forged = await browser.PostAsync(new Uri("/api/v1/disputes", UriKind.Relative), JsonContent.Create(new { }), Token);
        forged.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        using var fromApp = new HttpRequestMessage(HttpMethod.Post, "/api/v1/disputes") { Content = JsonContent.Create(new { }) };
        fromApp.Headers.Add("X-Requested-With", "dispute-portal");
        (await browser.SendAsync(fromApp, Token)).StatusCode.ShouldNotBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Signing_out_needs_this_session_s_own_id_so_another_site_cannot_sign_you_out()
    {
        await using var gateway = SignedInGateway(new() { ["customer_id"] = Client, ["session"] = "session-1" });
        var browser = gateway.CreateClient(new() { AllowAutoRedirect = false });

        (await browser.GetAsync(new Uri("/auth/logout", UriKind.Relative), Token)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await browser.GetAsync(new Uri("/auth/logout?session=other", UriKind.Relative), Token)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task The_app_learns_who_is_signed_in_and_how_to_sign_out()
    {
        await using var gateway = SignedInGateway(new() { ["customer_id"] = Client, ["given_name"] = "Thandiwe", ["session"] = "session-1" });

        var me = await gateway.CreateClient().GetFromJsonAsync<Dictionary<string, object>>("/auth/me", Token);

        me!["mode"].ToString().ShouldBe("signIn");
        me["signedIn"].ToString().ShouldBe("True");
        me["firstName"].ToString().ShouldBe("Thandiwe");
        me["kind"].ToString().ShouldBe("client");
        me["signOutUrl"].ToString().ShouldBe("/auth/logout?session=session-1");
    }

    [Fact]
    public async Task Without_sign_in_the_app_is_told_it_is_the_demo()
    {
        await using var gateway = new GatewayFactory { DemoCustomerId = Client };

        var me = await gateway.CreateClient().GetFromJsonAsync<Dictionary<string, object>>("/auth/me", Token);

        me!["mode"].ToString().ShouldBe("demo");
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<Dictionary<string, string>> ReadHeadersAsync(WebApplicationFactoryBase gateway, HttpRequestMessage request)
    {
        using (request)
        {
            var response = await gateway.CreateClient().SendAsync(request, Token);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<Dictionary<string, string>>(Token))!;
        }
    }

    /// <summary>
    /// The gateway with sign-in on. The identity provider's metadata is given directly, so no network is needed, and
    /// the signed-in user (or nobody) comes from a test scheme standing in for the session cookie.
    /// </summary>
    private static WebApplicationFactoryBase SignedInGateway(Dictionary<string, string>? user, string? apiAddress = null)
    {
        var factory = new GatewayFactory { ApiAddress = apiAddress ?? "http://127.0.0.1:1/", Settings = SignInSettings };
        return new WebApplicationFactoryBase(factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
            {
                options.Configuration = new OpenIdConnectConfiguration
                {
                    Issuer = IdentityProvider,
                    AuthorizationEndpoint = $"{IdentityProvider}/protocol/openid-connect/auth",
                    TokenEndpoint = $"{IdentityProvider}/protocol/openid-connect/token",
                    EndSessionEndpoint = $"{IdentityProvider}/protocol/openid-connect/logout",
                };
                options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(options.Configuration);
            });
            services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, TestUser>(TestUser.Name, _ => { });
            services.AddSingleton(new TestUser.Claims(user));
            services.PostConfigure<AuthenticationOptions>(options => options.DefaultAuthenticateScheme = TestUser.Name);
        })), factory);
    }

    /// <summary>Stands in for the session cookie: signs in the configured user, or nobody.</summary>
    private sealed class TestUser(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, TestUser.Claims claims)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string Name = "Test";

        public sealed record Claims(Dictionary<string, string>? Values);

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (claims.Values is null)
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var identity = new ClaimsIdentity(claims.Values.Select(c => new Claim(c.Key, c.Value)), Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Name)));
        }
    }

    /// <summary>Keeps the configured factory and the one it was built from alive and disposed together.</summary>
    private sealed class WebApplicationFactoryBase(
        Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> factory, GatewayFactory original) : IAsyncDisposable
    {
        public IServiceProvider Services => factory.Services;

        public HttpClient CreateClient(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions? options = null) =>
            options is null ? factory.CreateClient() : factory.CreateClient(options);

        public async ValueTask DisposeAsync()
        {
            await factory.DisposeAsync();
            await original.DisposeAsync();
        }
    }
}
