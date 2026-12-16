using DisputePortal.BuildingBlocks.Hosting;
using Yarp.ReverseProxy.Transforms;

namespace DisputePortal.Gateway;

/// <summary>
/// Tells the API who is making the request: a client on the client routes, a member of staff on the staff area. The
/// browser can never choose: any X-Customer-Id or X-Staff-* header it sends is removed on every route, and only the
/// gateway adds one.
/// </summary>
/// <remarks>
/// <para>
/// Until sign-in is built, the demo signs everyone in as one fictional client, configured in
/// <c>DemoIdentity:CustomerId</c>. With sign-in, the same header is set from the authenticated session instead (the
/// backend-for-frontend pattern), and nothing behind the gateway changes. Without the setting, no identity is sent and
/// the API answers 401.
/// </para>
/// <para>
/// The staff area (<c>/api/v1/staff</c>) is signed in the same way, from a persona the demo's picker sends in
/// X-Demo-Persona, matched against the fictional staff in <c>DemoIdentity:Staff</c>. Anyone can pick any persona,
/// supervisor included, which is the point of a demo and why it is only ever configured with fictional data. A staff
/// request never carries the client's identity, so a staff endpoint can never be reached as a client, and the other
/// way round.
/// </para>
/// </remarks>
internal static class DemoIdentity
{
    public const string Header = "X-Customer-Id";
    public const string PersonaHeader = "X-Demo-Persona";
    public const string StaffIdHeader = "X-Staff-Id";
    public const string StaffRoleHeader = "X-Staff-Role";
    public const string StaffNameHeader = "X-Staff-Name";

    private const string StaffPathPrefix = "/api/v1/staff";
    private static readonly string[] Roles = ["Agent", "Supervisor"];

    public static IReverseProxyBuilder AddCustomerIdentity(this IReverseProxyBuilder proxy, IConfiguration configuration, bool requireSigningKey)
    {
        // The key that signs the identity for the API (IdentitySignature). Required outside development, so a
        // deployment can't forget it and leave the API trusting unsigned headers.
        var signingKey = configuration[IdentitySignature.ConfigurationKey] is { Length: > 0 } hex
            ? IdentitySignature.KeyFrom(hex)
            : requireSigningKey
                ? throw new InvalidOperationException($"{IdentitySignature.ConfigurationKey} is not configured. Set the key the API shares, as hex.")
                : null;

        var customerId = configuration["DemoIdentity:CustomerId"];
        if (customerId is not null && !Guid.TryParse(customerId, out _))
        {
            throw new InvalidOperationException("DemoIdentity:CustomerId must be a GUID.");
        }

        var staff = ReadStaff(configuration);
        var signIn = SignIn.IsEnabled(configuration);

        return proxy.AddTransforms(context =>
        {
            context.AddRequestHeaderRemove(Header);
            context.AddRequestHeaderRemove(StaffIdHeader);
            context.AddRequestHeaderRemove(StaffRoleHeader);
            context.AddRequestHeaderRemove(StaffNameHeader);
            context.AddRequestHeaderRemove(PersonaHeader);
            context.AddRequestHeaderRemove(IdentitySignature.Header);

            context.AddRequestTransform(transform =>
            {
                var request = transform.HttpContext.Request;
                var headers = transform.ProxyRequest.Headers;
                if (signIn)
                {
                    AddSignedInIdentity(transform.HttpContext.User, request, headers);
                }
                else if (!request.Path.StartsWithSegments(StaffPathPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    if (customerId is not null)
                    {
                        headers.TryAddWithoutValidation(Header, customerId);
                    }
                }
                else if (staff.TryGetValue(request.Headers[PersonaHeader].ToString(), out var member))
                {
                    headers.TryAddWithoutValidation(StaffIdHeader, member.Id);
                    headers.TryAddWithoutValidation(StaffRoleHeader, member.Role);
                    headers.TryAddWithoutValidation(StaffNameHeader, member.Name);
                }

                if (signingKey is not null)
                {
                    var clock = transform.HttpContext.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;
                    var identity = new SignedIdentity(Value(headers, Header), Value(headers, StaffIdHeader), Value(headers, StaffRoleHeader), Value(headers, StaffNameHeader));
                    headers.TryAddWithoutValidation(
                        IdentitySignature.Header,
                        IdentitySignature.Sign(signingKey, clock.GetUtcNow(), request.Method, request.Path.Value ?? "/", identity));
                }

                return ValueTask.CompletedTask;
            });
        });
    }

    private static string? Value(System.Net.Http.Headers.HttpRequestHeaders headers, string name) =>
        headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;

    /// <summary>
    /// With sign-in on: the client's id on client routes, and the member of staff on the staff area, from the session's
    /// claims. A claim that isn't a valid id or a known role signs nobody in, so the API answers 401.
    /// </summary>
    private static void AddSignedInIdentity(System.Security.Claims.ClaimsPrincipal user, HttpRequest request, System.Net.Http.Headers.HttpRequestHeaders headers)
    {
        if (user.Identity?.IsAuthenticated != true)
        {
            return;
        }

        if (!request.Path.StartsWithSegments(StaffPathPrefix, StringComparison.OrdinalIgnoreCase))
        {
            if (Guid.TryParse(user.FindFirst(SignIn.CustomerIdClaim)?.Value, out var customerId) && customerId != Guid.Empty)
            {
                headers.TryAddWithoutValidation(Header, customerId.ToString());
            }

            return;
        }

        var role = user.FindFirst(SignIn.StaffRoleClaim)?.Value;
        if (Guid.TryParse(user.FindFirst(SignIn.StaffIdClaim)?.Value, out var staffId) && staffId != Guid.Empty
            && role is not null && Roles.Contains(role, StringComparer.Ordinal))
        {
            var name = user.FindFirst(SignIn.FirstNameClaim)?.Value;
            headers.TryAddWithoutValidation(StaffIdHeader, staffId.ToString());
            headers.TryAddWithoutValidation(StaffRoleHeader, role);
            headers.TryAddWithoutValidation(StaffNameHeader, string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl) ? "Colleague" : name.Trim());
        }
    }

    /// <summary>The configured demo staff by persona key. A persona that is half set up stops the gateway starting.</summary>
    private static Dictionary<string, StaffPersona> ReadStaff(IConfiguration configuration)
    {
        var staff = new Dictionary<string, StaffPersona>(StringComparer.OrdinalIgnoreCase);
        foreach (var section in configuration.GetSection("DemoIdentity:Staff").GetChildren())
        {
            var id = section["Id"];
            var role = section["Role"];
            var name = section["Name"];
            if (!Guid.TryParse(id, out var parsed) || parsed == Guid.Empty)
            {
                throw new InvalidOperationException($"DemoIdentity:Staff:{section.Key}:Id must be a GUID.");
            }

            if (role is null || !Roles.Contains(role, StringComparer.Ordinal))
            {
                throw new InvalidOperationException($"DemoIdentity:Staff:{section.Key}:Role must be Agent or Supervisor.");
            }

            if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl))
            {
                throw new InvalidOperationException($"DemoIdentity:Staff:{section.Key}:Name must be a first name.");
            }

            staff[section.Key] = new StaffPersona(parsed.ToString(), role, name.Trim());
        }

        return staff;
    }

    private sealed record StaffPersona(string Id, string Role, string Name);
}
