using System.Xml.Linq;
using Hoshin.Workflows;
using Xunit;

namespace Hoshin.Tests.Statecharts;

public sealed class ProjectWiringTests
{
    private static readonly string RepoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    [Fact]
    public void Shokunin_is_pinned_once_to_0_3_0()
    {
        var props = XDocument.Load(Path.Combine(RepoRoot, "Directory.Build.props"));
        var pinned = props.Descendants("ShokuninVersion").Select(e => e.Value.Trim()).ToList();
        Assert.Equal(["0.3.0"], pinned);

        var shokuninReferences = Directory
            .EnumerateFiles(Path.Combine(RepoRoot, "src"), "*.csproj", SearchOption.AllDirectories)
            .SelectMany(path => XDocument.Load(path).Descendants("PackageReference"))
            .Where(r => ((string?)r.Attribute("Include"))?.StartsWith("Shokunin.", StringComparison.Ordinal) == true)
            .ToList();

        Assert.NotEmpty(shokuninReferences);
        Assert.All(shokuninReferences, r => Assert.Equal("$(ShokuninVersion)", (string?)r.Attribute("Version")));
    }

    [Fact]
    public void Hoshin_Workflow_still_references_only_Markdig_and_Gherkin()
    {
        var path = Path.Combine(RepoRoot, "src", "Hoshin.Workflow", "Hoshin.Workflow.csproj");
        var includes = XDocument.Load(path)
            .Descendants("PackageReference")
            .Select(r => (string?)r.Attribute("Include"))
            .OfType<string>()
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.Equal(["Gherkin", "Markdig"], includes);
    }

    [Fact]
    public void Workflows_assembly_does_not_reference_the_cli_or_agents()
    {
        var referenced = typeof(HoshinWorkflowsExtensions).Assembly.GetReferencedAssemblies().Select(a => a.Name).ToList();
        Assert.DoesNotContain("Hoshin.Cli", referenced);
        Assert.DoesNotContain("Hoshin.Agents", referenced);
    }

    [Fact]
    public void Nuget_config_carries_no_token()
    {
        var config = XDocument.Load(Path.Combine(RepoRoot, "nuget.config"));
        var passwords = config.Descendants("add")
            .Where(e => (string?)e.Attribute("key") == "ClearTextPassword")
            .Select(e => (string?)e.Attribute("value"))
            .ToList();
        Assert.NotEmpty(passwords);
        Assert.All(passwords, p => Assert.Equal("%SHOKUNIN_NUGET_TOKEN%", p));
    }
}
