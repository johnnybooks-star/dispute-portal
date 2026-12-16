using DisputePortal.BuildingBlocks.Hosting;
using DisputePortal.Disputes.Application;

namespace DisputePortal.Disputes.Api;

/// <summary>
/// Reads the member of staff from the X-Staff-Id, X-Staff-Role and X-Staff-Name headers. Only the gateway can set
/// them: it removes any the browser sends, on every route, and adds them only for the staff area. Requests without a
/// valid staff identity are refused with 401, so a client can never reach a staff endpoint.
/// </summary>
internal sealed class StaffIdentity : IEndpointFilter
{
    public const string IdHeader = "X-Staff-Id";
    public const string RoleHeader = "X-Staff-Role";
    public const string NameHeader = "X-Staff-Name";

    private const string ItemKey = "staff-member";

    public static StaffMember Of(HttpContext http) => (StaffMember)http.Items[ItemKey]!;

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var headers = http.Request.Headers;
        if (!Guid.TryParse(headers[IdHeader].ToString(), out var id) || id == Guid.Empty
            || !Enum.TryParse<StaffRole>(headers[RoleHeader].ToString(), ignoreCase: false, out var role)
            || !Enum.IsDefined(role)
            || !http.RequestServices.GetRequiredService<IdentitySigningKey>().Accepts(
                http, new SignedIdentity(null, headers[IdHeader].ToString(), headers[RoleHeader].ToString(), headers[NameHeader].ToString())))
        {
            return TypedResults.Problem(
                title: "Please sign in",
                detail: "Please sign in as a member of staff to use the workbench.",
                statusCode: StatusCodes.Status401Unauthorized);
        }

        var name = headers[NameHeader].ToString();
        http.Items[ItemKey] = new StaffMember(id, role, string.IsNullOrWhiteSpace(name) ? "Colleague" : name.Trim());
        return await next(context);
    }
}

/// <summary>
/// Marks an endpoint as protected by <see cref="StaffIdentity"/>, so the endpoint protection test can see it. Added
/// together with the filter by <see cref="StaffIdentityExtensions.RequireStaffIdentity"/>.
/// </summary>
public sealed class StaffIdentityRequired;

internal static class StaffIdentityExtensions
{
    /// <summary>Requires a signed-in member of staff on every endpoint in the group, and says so in the metadata.</summary>
    public static RouteGroupBuilder RequireStaffIdentity(this RouteGroupBuilder group) =>
        group.AddEndpointFilter<StaffIdentity>().WithMetadata(new StaffIdentityRequired());
}
