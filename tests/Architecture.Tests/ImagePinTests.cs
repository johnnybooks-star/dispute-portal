using System.Text.RegularExpressions;

namespace DisputePortal.Architecture.Tests;

/// <summary>
/// Every container image and CI action is pinned to an exact digest. A tag such as <c>postgres:18.7-alpine</c> can be
/// moved to different content by whoever controls the registry; a digest cannot. Unpinned, a compromised or broken
/// upstream release would enter the build without a change in this repository.
/// </summary>
/// <remarks>
/// Dependabot proposes digest updates, so pinning costs a review, not manual upkeep.
/// </remarks>
public sealed partial class ImagePinTests
{
    private static readonly string[] KubernetesFiles = ["deploy/kind/dependencies.yaml", "deploy/helm/dispute-portal/values.yaml"];

    [Fact]
    public void Every_dockerfile_base_image_is_pinned_to_a_digest()
    {
        var stages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unpinned = new List<string>();

        foreach (var line in File.ReadLines(RepoFiles.Resolve("Dockerfile")))
        {
            var from = FromLine().Match(line);
            if (!from.Success)
            {
                continue;
            }

            // A FROM naming an earlier stage builds on that stage, which is already checked.
            var image = from.Groups["image"].Value;
            if (!stages.Contains(image) && !IsPinnedImage(image))
            {
                unpinned.Add(image);
            }

            if (from.Groups["stage"].Success)
            {
                stages.Add(from.Groups["stage"].Value);
            }
        }

        stages.ShouldNotBeEmpty("the scan must have found the Dockerfile's stages");
        unpinned.ShouldBeEmpty();
    }

    [Fact]
    public void Every_compose_image_is_pinned_to_a_digest()
    {
        var images = ImageLine().Matches(File.ReadAllText(RepoFiles.Resolve("docker-compose.yml")))
            .Select(match => match.Groups["image"].Value)
            .ToList();

        images.ShouldNotBeEmpty("the scan must have found the compose file's images");
        images.Where(image => !IsPinnedImage(image)).ShouldBeEmpty();
    }

    [Fact]
    public void Every_kubernetes_image_is_pinned_to_a_digest()
    {
        // The chart's own images are pinned per environment by digest in its values; everything else it or the test
        // cluster runs is pinned here.
        var images = KubernetesFiles
            .SelectMany(file => ImageLine().Matches(File.ReadAllText(RepoFiles.Resolve(file))).Select(match => match.Groups["image"].Value))
            .Concat(ImageFlag().Matches(File.ReadAllText(RepoFiles.Resolve("scripts/kind-smoke.sh"))).Select(match => match.Groups["image"].Value))
            .ToList();

        images.Count.ShouldBeGreaterThanOrEqualTo(5, "the scan must have found the cluster's images");
        var script = File.ReadAllText(RepoFiles.Resolve("scripts/kind-smoke.sh"));
        images.Where(image => !IsPinnedImage(image) && !BuiltByTheKindScript(image, script)).ShouldBeEmpty();
    }

    [Fact]
    public void Every_ci_action_is_pinned_to_a_commit()
    {
        var actions = Directory.EnumerateFiles(RepoFiles.Resolve(".github"), "*.yml", SearchOption.AllDirectories)
            .SelectMany(file => UsesLine().Matches(File.ReadAllText(file))
                .Select(match => $"{Path.GetFileName(file)}: {match.Groups["action"].Value}"))
            .ToList();

        actions.ShouldNotBeEmpty("the scan must have found the workflows' actions");

        // Actions in this repository (./...) are reviewed with it. Anything else needs a full 40-character commit
        // hash: a tag or branch can be moved, and a short hash can collide.
        actions.Where(action => !action.Contains(": ./", StringComparison.Ordinal) && !PinnedAction().IsMatch(action))
            .ShouldBeEmpty();
    }

    [Fact]
    public void The_database_tests_run_on_the_postgresql_image_that_ships()
    {
        string[] files =
        [
            "docker-compose.yml", "Dockerfile", "tests/Disputes.Infrastructure.Tests/PostgresDatabase.cs",
            "deploy/kind/dependencies.yaml", "deploy/helm/dispute-portal/values.yaml", "scripts/kind-smoke.sh",
        ];
        var shipped = files.Select(file => (File: file, Images: PostgresImages(File.ReadAllText(RepoFiles.Resolve(file))).ToList())).ToList();

        shipped.Where(entry => entry.Images.Count == 0).Select(entry => entry.File).ShouldBeEmpty("each of these names the PostgreSQL image");
        shipped.SelectMany(entry => entry.Images).Distinct().Count().ShouldBe(1);
    }

    [Theory]
    [InlineData("postgres:18.7-alpine", false)]
    [InlineData("postgres:latest", false)]
    [InlineData("postgres@sha256:4239b4ee", false)]
    [InlineData("postgres:18.7-alpine@sha256:4239b4eefbca93fc6c8acc998198c6fdccfdf74d1c05f4aebf882998bdc01411", true)]
    public void A_digest_must_be_complete_to_count_as_a_pin(string image, bool pinned) =>
        IsPinnedImage(image).ShouldBe(pinned);

    private static bool IsPinnedImage(string image) => PinnedImage().IsMatch(image);

    /// <summary>
    /// An image the kind script builds from this checkout and loads into the throwaway cluster, as the chart's own are:
    /// it has no digest until it is built, and nothing can pull another one in its place (ci.local is not a registry,
    /// and the pull policy is Never). Only a target the script really builds counts.
    /// </summary>
    private static bool BuiltByTheKindScript(string image, string script)
    {
        var built = KindBuild().Match(script);
        return built.Success && LocalImage().Match(image) is { Success: true } local
            && built.Groups["targets"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(local.Groups["target"].Value);
    }

    [GeneratedRegex(@"^for component in (?<targets>[a-z -]+); do\s*\n\s*docker build ", RegexOptions.Multiline)]
    private static partial Regex KindBuild();

    [GeneratedRegex(@"^ci\.local/dispute-portal-(?<target>[a-z-]+):ci$")]
    private static partial Regex LocalImage();

    private static IEnumerable<string> PostgresImages(string text) =>
        PostgresImage().Matches(text).Select(match => match.Value);

    // FROM [--platform=...] image [AS stage]
    [GeneratedRegex(@"^\s*FROM\s+(?:--\S+\s+)*(?<image>\S+)(?:\s+AS\s+(?<stage>\S+))?", RegexOptions.IgnoreCase)]
    private static partial Regex FromLine();

    [GeneratedRegex(@"^[ \t]*image:[ \t]*[""']?(?<image>[^\s""'#]+)", RegexOptions.Multiline)]
    private static partial Regex ImageLine();

    [GeneratedRegex(@"--image=(?<image>\S+)")]
    private static partial Regex ImageFlag();

    [GeneratedRegex(@"^\s*(?:-\s*)?uses:\s*[""']?(?<action>[^\s""'#]+)", RegexOptions.Multiline)]
    private static partial Regex UsesLine();

    [GeneratedRegex(@"@sha256:[0-9a-f]{64}$")]
    private static partial Regex PinnedImage();

    [GeneratedRegex(@"@[0-9a-f]{40}$")]
    private static partial Regex PinnedAction();

    [GeneratedRegex(@"postgres:[\w.-]+@sha256:[0-9a-f]{64}")]
    private static partial Regex PostgresImage();
}
