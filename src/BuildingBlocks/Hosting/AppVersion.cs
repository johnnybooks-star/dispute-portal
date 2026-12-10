using System.Reflection;

namespace DisputePortal.BuildingBlocks.Hosting;

/// <summary>
/// The running application's version, taken from the entry assembly. Builds include the git commit, for example
/// <c>1.0.0+3f2a9c1e...</c>: from the local checkout during development, and from the SOURCE_REVISION build argument
/// in container images. Telemetry reports the full value so every trace and metric points at an exact commit.
/// </summary>
public static class AppVersion
{
    public static string Current { get; } =
        Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "unknown";

    /// <summary>
    /// The version with the commit shortened to seven characters, for anonymous callers: enough for support to identify
    /// the build without publishing the full commit.
    /// </summary>
    public static string Abbreviated { get; } = Abbreviate(Current);

    private static string Abbreviate(string version)
    {
        var plus = version.IndexOf('+', StringComparison.Ordinal);
        return plus >= 0 && version.Length > plus + 8 ? version[..(plus + 8)] : version;
    }
}
