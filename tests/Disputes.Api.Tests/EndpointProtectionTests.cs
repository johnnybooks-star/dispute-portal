using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace DisputePortal.Disputes.Api.Tests;

/// <summary>
/// Every API endpoint is closed unless it says otherwise. Each one must require the signed-in client or a member of
/// staff, or be marked public on purpose, so an endpoint added to the wrong group fails here instead of shipping open.
/// </summary>
public sealed class EndpointProtectionTests(ApiFactory api) : IClassFixture<ApiFactory>
{
    [Fact]
    public void Every_api_endpoint_requires_the_client_or_is_marked_public_on_purpose()
    {
        using var client = api.CreateClient();
        var endpoints = api.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api", StringComparison.Ordinal) == true)
            .ToList();

        endpoints.ShouldNotBeEmpty();
        var open = endpoints
            .Where(e => e.Metadata.GetMetadata<CustomerIdentityRequired>() is null
                && e.Metadata.GetMetadata<StaffIdentityRequired>() is null
                && e.Metadata.GetMetadata<IAllowAnonymous>() is null)
            .Select(e => e.DisplayName)
            .ToList();
        open.ShouldBeEmpty();

        // The public list is short and known: only the service status.
        endpoints.Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .Select(e => e.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName)
            .Distinct()
            .ShouldBe(["GetStatus"]);
    }
}
