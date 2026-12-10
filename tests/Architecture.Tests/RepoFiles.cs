namespace DisputePortal.Architecture.Tests;

/// <summary>
/// Locates the repository root and its build files so tests can check the solution's real configuration.
/// </summary>
internal static class RepoFiles
{
    // Generated, downloaded or version-control folders that never contain source build files.
    private static readonly string[] IgnoredFolders = ["bin", "obj", "node_modules", ".git"];

    /// <summary>The folder that contains <c>DisputePortal.slnx</c>.</summary>
    public static DirectoryInfo Root { get; } = FindRoot();

    /// <summary>Converts a repository-relative path such as <c>src/Gateway/Gateway.csproj</c> into an absolute path.</summary>
    public static string Resolve(string relativePath) =>
        Path.Combine(Root.FullName, relativePath.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Returns the file's path relative to the repository root, for readable test failure messages.</summary>
    public static string Relative(FileInfo file) => Path.GetRelativePath(Root.FullName, file.FullName);

    /// <summary>Every project file, props file and NuGet lock file in the repository.</summary>
    public static IEnumerable<FileInfo> BuildFiles() => BuildFilesUnder(Root);

    private static IEnumerable<FileInfo> BuildFilesUnder(DirectoryInfo directory)
    {
        foreach (var file in directory.EnumerateFiles().Where(IsBuildFile))
        {
            yield return file;
        }

        // Skip ignored folders entirely rather than filtering afterwards; node_modules alone can hold thousands of files.
        foreach (var child in directory.EnumerateDirectories().Where(d => !IgnoredFolders.Contains(d.Name)))
        {
            foreach (var file in BuildFilesUnder(child))
            {
                yield return file;
            }
        }
    }

    private static bool IsBuildFile(FileInfo file) =>
        file.Extension is ".csproj" or ".props" || file.Name == "packages.lock.json";

    // Tests run from bin/<configuration>/<framework>, so walk up until the solution file is found.
    private static DirectoryInfo FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "DisputePortal.slnx")))
            {
                return directory;
            }
        }

        throw new InvalidOperationException($"DisputePortal.slnx not found above {AppContext.BaseDirectory}.");
    }
}
