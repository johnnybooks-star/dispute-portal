using System.Reflection;

namespace DisputePortal.BuildingBlocks.Hosting;

/// <summary>
/// The running application's version, taken from the entry assembly. Builds from a git checkout include the commit,
/// for example <c>1.0.0+3f2a9c1</c>, which ties telemetry and status responses to an exact commit.
/// </summary>
public static class AppVersion
{
    public static string Current { get; } =
        Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "unknown";
}
