using System.Text.Json;

namespace DisputePortal.Architecture.Tests;

/// <summary>
/// Reads NuGet lock files (packages.lock.json). A lock file records a project's complete resolved dependency graph:
/// direct and transitive packages and project references, including anything added through shared props files.
/// </summary>
internal static class LockFiles
{
    /// <summary>Every dependency id in the lock file, across all target frameworks.</summary>
    public static List<string> DependencyIds(string path)
    {
        using var stream = File.OpenRead(path);
        using var lockFile = JsonDocument.Parse(stream);

        if (!lockFile.RootElement.TryGetProperty("dependencies", out var frameworks))
        {
            return [];
        }

        return frameworks.EnumerateObject()
            .SelectMany(framework => framework.Value.EnumerateObject().Select(dependency => dependency.Name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
