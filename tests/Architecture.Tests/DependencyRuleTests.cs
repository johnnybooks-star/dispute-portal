using System.Reflection;
using System.Xml.Linq;
using DisputePortal.Disputes.Application;
using DisputePortal.Disputes.Domain;

namespace DisputePortal.Architecture.Tests;

/// <summary>
/// Enforces the Clean Architecture dependency rule for the disputes module: dependencies point inwards only.
/// The domain depends on nothing, and the application layer depends on the domain alone.
/// </summary>
/// <remarks>
/// Each rule is checked in two places. The project file shows what a layer is allowed to use; the compiled assembly
/// shows what it actually uses. The compiler drops references that no code uses, so both checks are needed.
/// </remarks>
public sealed class DependencyRuleTests
{
    private const string DomainProject = "src/Disputes/Disputes.Domain/Disputes.Domain.csproj";
    private const string ApplicationProject = "src/Disputes/Disputes.Application/Disputes.Application.csproj";

    [Fact]
    public void Domain_project_has_no_project_or_package_references()
    {
        var project = XDocument.Load(RepoFiles.Resolve(DomainProject));

        Includes(project, "ProjectReference").ShouldBeEmpty();
        Includes(project, "PackageReference").ShouldBeEmpty();
    }

    [Fact]
    public void Application_project_references_only_the_domain() =>
        Includes(XDocument.Load(RepoFiles.Resolve(ApplicationProject)), "ProjectReference")
            .Select(include => Path.GetFileNameWithoutExtension(include))
            .ShouldBeSubsetOf(["Disputes.Domain"]);

    [Fact]
    public void Domain_assembly_uses_no_other_solution_assembly() =>
        SolutionReferences(typeof(DomainAssembly).Assembly).ShouldBeEmpty();

    [Fact]
    public void Application_assembly_uses_only_the_domain() =>
        SolutionReferences(typeof(ApplicationAssembly).Assembly)
            .ShouldBeSubsetOf(["DisputePortal.Disputes.Domain"]);

    /// <summary>Returns the Include values of the given item type, with paths normalised to forward slashes.</summary>
    private static string[] Includes(XDocument project, string itemType) =>
        project.Descendants(itemType)
            .Select(item => (string?)item.Attribute("Include"))
            .OfType<string>()
            .Select(include => include.Replace('\\', '/'))
            .ToArray();

    /// <summary>Returns the names of the solution's own assemblies that the given assembly references.</summary>
    private static string[] SolutionReferences(Assembly assembly) =>
        assembly.GetReferencedAssemblies()
            .Select(reference => reference.Name)
            .OfType<string>()
            .Where(name => name.StartsWith("DisputePortal.", StringComparison.Ordinal))
            .ToArray();
}
