using System.Xml.Linq;

namespace DisputePortal.Architecture.Tests;

/// <summary>
/// Enforces ADR-0015: the packages it excludes, and their extension packages, must not enter the .NET build.
/// </summary>
/// <remarks>
/// Project files, props files and NuGet lock files are all scanned. The lock files matter because an excluded package
/// can arrive indirectly as a dependency of an allowed one, and only the lock file shows that.
/// </remarks>
public sealed class LicenceHygieneTests
{
    private static readonly string[] BannedPackages = ["MediatR", "AutoMapper", "MassTransit", "FluentAssertions", "Moq"];

    [Fact]
    public void No_banned_package_is_referenced()
    {
        var offenders = RepoFiles.BuildFiles()
            .SelectMany(file => PackageIds(file).Where(IsBanned).Select(id => $"{RepoFiles.Relative(file)}: {id}"))
            .ToList();

        offenders.ShouldBeEmpty();
    }

    // The next two tests prove the scan reads real files. Without them, a broken file search would find nothing and
    // the test above would still pass.

    [Fact]
    public void Scan_reads_one_lock_file_per_project()
    {
        var projectCount = RepoFiles.BuildFiles().Count(file => file.Extension == ".csproj");
        var lockFileCount = RepoFiles.BuildFiles().Count(IsLockFile);

        projectCount.ShouldBeGreaterThan(0);
        lockFileCount.ShouldBe(projectCount);
    }

    [Fact]
    public void Scan_finds_direct_and_transitive_packages()
    {
        var packageIds = RepoFiles.BuildFiles().SelectMany(PackageIds).ToList();

        packageIds.ShouldContain("xunit.v3");

        // xunit.v3.assert is only ever a transitive dependency, so it can only have come from a lock file.
        packageIds.ShouldContain("xunit.v3.assert");
    }

    [Theory]
    [InlineData("MediatR")]
    [InlineData("mediatr")]
    [InlineData("MediatR.Contracts")]
    [InlineData("AutoMapper")]
    [InlineData("MassTransit.Kafka")]
    [InlineData("FluentAssertions")]
    [InlineData("Moq")]
    public void Banned_packages_and_their_extensions_are_detected(string packageId) =>
        IsBanned(packageId).ShouldBeTrue();

    [Theory]
    [InlineData("Microsoft.Extensions.Hosting")]
    [InlineData("Confluent.Kafka")]
    [InlineData("Shouldly")]
    [InlineData("Moqtail")]
    [InlineData("AutoMapperLike")]
    public void Similar_names_are_not_flagged(string packageId) =>
        IsBanned(packageId).ShouldBeFalse();

    /// <summary>
    /// A package is banned if its id matches a banned name or extends one (for example <c>MassTransit.Kafka</c>).
    /// Matching on the full segment avoids false positives such as <c>Moqtail</c>.
    /// </summary>
    private static bool IsBanned(string packageId) =>
        BannedPackages.Any(banned =>
            packageId.Equals(banned, StringComparison.OrdinalIgnoreCase) ||
            packageId.StartsWith(banned + ".", StringComparison.OrdinalIgnoreCase));

    private static bool IsLockFile(FileInfo file) => file.Name == "packages.lock.json";

    private static List<string> PackageIds(FileInfo file) =>
        IsLockFile(file) ? LockFiles.DependencyIds(file.FullName) : MsBuildPackageIds(file);

    /// <summary>Package ids declared in a project or props file, whether referenced, versioned or updated.</summary>
    private static List<string> MsBuildPackageIds(FileInfo file) =>
        XDocument.Load(file.FullName)
            .Descendants()
            .Where(e => e.Name.LocalName is "PackageReference" or "PackageVersion" or "GlobalPackageReference")
            .Select(e => (string?)e.Attribute("Include") ?? (string?)e.Attribute("Update"))
            .OfType<string>()
            .ToList();
}
