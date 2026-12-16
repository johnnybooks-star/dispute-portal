using DisputePortal.BuildingBlocks.Hosting;
using Yarp.ReverseProxy.Configuration;

namespace DisputePortal.Gateway;

/// <summary>
/// The one route that takes a file: a client adding a document to a dispute. It is allowed a body big enough for the
/// largest document the API accepts and the form around it; every other request keeps the small default limit.
/// </summary>
internal static class DocumentUploads
{
    public const string RouteId = "api-documents";

    /// <summary>The API's 5 MB document limit, plus room for the multipart form around it.</summary>
    public const long MaxBodyBytes = (5 * 1024 * 1024) + (64 * 1024);

    public static void AllowLargerBodies(IEndpointConventionBuilder endpoint, RouteConfig route)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(route);
        if (route.RouteId == RouteId)
        {
            endpoint.WithMetadata(new LargeRequestBody(MaxBodyBytes, "Please choose a file of up to 5 MB."));
        }
    }
}
