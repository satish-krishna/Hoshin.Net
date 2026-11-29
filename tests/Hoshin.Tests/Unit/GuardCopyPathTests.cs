using Hoshin.Cli.Hooks;
using Hoshin.Workflow.Engine;
using Xunit;

namespace Hoshin.Tests.Unit;

/// <summary>
/// A change's copy lives under <c>&lt;workspace&gt;/.hoshin/copies/&lt;change&gt;</c>, so the guard must judge a build's
/// writes by their path inside the repository, not by the folder names above it (real run 1, F3).
/// </summary>
public sealed class GuardCopyPathTests
{
    private static (TempDir Temp, string Root, WorkflowRepo Repo, CurrentStep Step) ImplementInACopy()
    {
        var tmp = new TempDir("hoshin-copy-guard-");
        var root = Path.Combine(tmp.Path, "ws", ".hoshin", "copies", "c1");
        TestGitFixture.InitRepo(root, new Dictionary<string, string>
        {
            ["src/app.mjs"] = "export const x = 1;\n",
            [".hoshin/change.jsonc"] = """
                { "version": 1, "change": "c1", "type": "feat", "scope": "app", "base": "main" }
                """,
            [".hoshin/plan.md"] = """
                ```jsonc
                { "layout": 2, "system": "app", "status": "accepted" }
                ```

                # Plan: Copy

                ## Tasks

                ### T1: First

                ```jsonc
                { "id": "T1", "kind": "red-green", "updates": ["test/t1.test.mjs"], "repo": "c1", "test": ["node", "--test", "test/t1.test.mjs"] }
                ```

                #### Change
                Do T1.

                #### Tests
                Test T1.
                """,
        });

        var repo = TestServices.FindRepo(root)!;
        var state = TestServices.ReadState(repo)!;
        var step = Assert.IsType<Implement>(WorkflowEngine.Next(state));
        TestServices.WorkflowRunner.Issue(repo, state, step, "s1");
        return (tmp, root, repo, repo.ReadStep()!);
    }

    [Fact]
    public void InACopy_TheBuildMayWriteItsTests()
    {
        var (tmp, root, repo, step) = ImplementInACopy();
        using var _ = tmp;

        Assert.Null(GuardStepEvaluator.CheckBuildTargetPath(Path.Combine(root, "test", "t1.test.mjs"), repo, step));
    }

    [Theory]
    [InlineData(".hoshin.json")]
    [InlineData(".git/config")]
    [InlineData(".hoshin/plan.md")]
    [InlineData(".agents/hooks.json")]
    [InlineData(".claude-plugin/plugin.json")]
    public void InACopy_TheProtectedPathsInsideTheRepositoryAreStillRefused(string relative)
    {
        var (tmp, root, repo, step) = ImplementInACopy();
        using var _ = tmp;

        Assert.NotNull(GuardStepEvaluator.CheckBuildTargetPath(Path.Combine(root, relative), repo, step));
    }

    [Fact]
    public void InACopy_AnotherCopyOutsideTheRepositoryIsStillRefused()
    {
        var (tmp, root, repo, step) = ImplementInACopy();
        using var _ = tmp;

        var otherCopy = Path.Combine(Path.GetDirectoryName(root)!, "c2", "src", "app.mjs");
        Assert.NotNull(GuardStepEvaluator.CheckBuildTargetPath(otherCopy, repo, step));
    }

    [Fact]
    public void CheckoutPathForms_CoverTheWindowsForwardSlashAndGitBashSpellings()
    {
        var forms = GuardStepEvaluator.CheckoutPathForms(@"D:\Repos\.hoshin\copies\c1\");

        Assert.Equal([@"D:\Repos\.hoshin\copies\c1", "D:/Repos/.hoshin/copies/c1", "/d/Repos/.hoshin/copies/c1"], forms);
        Assert.Equal(["/ws/.hoshin/copies/c1"], GuardStepEvaluator.CheckoutPathForms("/ws/.hoshin/copies/c1"));
    }
}
