using System.Text.Json;
using System.Xml.Linq;

namespace DisputePortal.Architecture.Tests;

/// <summary>
/// Enforces ADR-0015: packages with commercial licences or a history of trust issues must not enter the build.
/// </summary>
/// <remarks>
/// Project files, props files and NuGet lock files are all scanned. The lock files matter because a banned package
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

    // Proves the scan reads real files. Without it, a broken file search would find nothing and the test above would still pass.
    [Fact]
    public void Scan_finds_the_solution_packages()
    {
        var packageIds = RepoFiles.BuildFiles().SelectMany(PackageIds).ToList();

        packageIds.ShouldContain("xunit.v3");
        packageIds.ShouldContain("Microsoft.Extensions.Hosting");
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

    private static List<string> PackageIds(FileInfo file) =>
        file.Name == "packages.lock.json" ? LockFilePackageIds(file) : MsBuildPackageIds(file);

    /// <summary>Package ids declared in a project or props file, whether referenced, versioned or updated.</summary>
    private static List<string> MsBuildPackageIds(FileInfo file) =>
        XDocument.Load(file.FullName)
            .Descendants()
            .Where(e => e.Name.LocalName is "PackageReference" or "PackageVersion" or "GlobalPackageReference")
            .Select(e => (string?)e.Attribute("Include") ?? (string?)e.Attribute("Update"))
            .OfType<string>()
            .ToList();

    /// <summary>Every package id in a NuGet lock file, including transitive dependencies, across all target frameworks.</summary>
    private static List<string> LockFilePackageIds(FileInfo file)
    {
        using var stream = file.OpenRead();
        using var lockFile = JsonDocument.Parse(stream);

        if (!lockFile.RootElement.TryGetProperty("dependencies", out var frameworks))
        {
            return [];
        }

        return frameworks.EnumerateObject()
            .SelectMany(framework => framework.Value.EnumerateObject().Select(package => package.Name))
            .ToList();
    }
}
