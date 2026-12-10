using System.Reflection;
using DisputePortal.Disputes.Application;
using DisputePortal.Disputes.Domain;

namespace DisputePortal.Architecture.Tests;

/// <summary>
/// Enforces the Clean Architecture dependency rule for the disputes module: dependencies point inwards only.
/// The domain depends on nothing, and the application layer depends on the domain alone.
/// </summary>
/// <remarks>
/// Each rule is checked in two places. The lock file shows every package and project the layer can use, however it was
/// added. The compiled assembly shows what the code actually uses, which catches anything the lock file cannot see.
/// </remarks>
public sealed class DependencyRuleTests
{
    private const string DomainLockFile = "src/Disputes/Disputes.Domain/packages.lock.json";
    private const string ApplicationLockFile = "src/Disputes/Disputes.Application/packages.lock.json";
    private const string DomainAssemblyName = "DisputePortal.Disputes.Domain";

    [Fact]
    public void Domain_has_no_package_or_project_dependencies() =>
        LockFiles.DependencyIds(RepoFiles.Resolve(DomainLockFile)).ShouldBeEmpty();

    [Fact]
    public void Application_depends_only_on_the_domain() =>
        LockFiles.DependencyIds(RepoFiles.Resolve(ApplicationLockFile)).ShouldBeSubsetOf([DomainAssemblyName]);

    [Fact]
    public void Domain_assembly_uses_only_the_base_class_library() =>
        NonFrameworkReferences(typeof(DomainAssembly).Assembly).ShouldBeEmpty();

    [Fact]
    public void Application_assembly_uses_only_the_base_class_library_and_the_domain() =>
        NonFrameworkReferences(typeof(ApplicationAssembly).Assembly).ShouldBeSubsetOf([DomainAssemblyName]);

    /// <summary>Referenced assemblies other than the .NET base class library (System.* and netstandard).</summary>
    private static string[] NonFrameworkReferences(Assembly assembly) =>
        assembly.GetReferencedAssemblies()
            .Select(reference => reference.Name)
            .OfType<string>()
            .Where(name => !IsBaseClassLibrary(name))
            .ToArray();

    private static bool IsBaseClassLibrary(string assemblyName) =>
        assemblyName == "netstandard" ||
        assemblyName == "System" ||
        assemblyName.StartsWith("System.", StringComparison.Ordinal);
}
