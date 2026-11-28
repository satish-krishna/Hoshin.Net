using Hoshin.Workflow.Engine;
using Xunit;

namespace Hoshin.Tests.Unit;

/// <summary>
/// D5's second kind (real run 1, F6): a task whose plan names only test files and gives a test command changes only
/// tests. It is accepted on Green alone, committed as one <c>test</c> commit, and its Red is recorded as not observed,
/// as the original's build log does.
/// </summary>
public sealed class TestOnlyTaskPolicyTests
{
    private const string PassingTest = """
        import test from 'node:test';
        import assert from 'node:assert/strict';
        import { x } from '../src/app.mjs';
        test('x', () => { assert.equal(x, 1); });
        """;

    private static string InitRepo(TempDir tmp, string files)
    {
        var repoDir = Path.Combine(tmp.Path, "repo");
        TestGitFixture.InitRepo(repoDir, new Dictionary<string, string>
        {
            ["src/app.mjs"] = "export const x = 1;\n",
            ["test/t1.test.mjs"] = PassingTest,
            [".hoshin/change.jsonc"] = """
                { "version": 1, "change": "f6-test-only", "type": "feat", "scope": "app", "base": "main" }
                """,
            [".hoshin/plan.md"] = $$"""
                ```jsonc
                { "layout": 2, "system": "app", "status": "accepted" }
                ```

                # Plan: Fix the test

                ## Tasks

                ### T1: Fix the test's synchronization

                ```jsonc
                { "id": "T1", "repo": "repo", "files": {{files}}, "test": ["node", "--test", "test/t1.test.mjs"] }
                ```

                #### Change
                Make the test wait for the right thing.

                #### Tests
                The task changes only the test.
                """,
        });
        return repoDir;
    }

    private static (WorkflowRepo Repo, string StartHead, WorkflowTask Task) Issue(string repoDir)
    {
        var repo = TestServices.FindRepo(repoDir)!;
        var startHead = repo.Head();
        var state = TestServices.ReadState(repo)!;
        var step = Assert.IsType<Implement>(WorkflowEngine.Next(state));
        TestServices.WorkflowRunner.Issue(repo, state, step, "s1");
        return (repo, startHead, Assert.Single(state.Plan.Tasks));
    }

    [Fact]
    public void ATaskThatNamesOnlyTests_IsAcceptedOnGreen_AsOneTestCommit()
    {
        using var tmp = new TempDir("hoshin-f6-pass-");
        var repoDir = InitRepo(tmp, """["test/t1.test.mjs"]""");
        var (repo, startHead, _) = Issue(repoDir);

        TestGitFixture.Write(Path.Combine(repoDir, "test", "t1.test.mjs"), PassingTest + "test('x again', () => { assert.equal(x, 1); });\n");
        var verdict = TestServices.WorkflowRunner.EvaluateAndCommitTask(repo, TestServices.ReadState(repo)!, "T1", 1);

        Assert.True(verdict.Passed, string.Join("; ", verdict.Reasons));
        Assert.Equal(RedGreenPolicy.TestOnlyRedSummary, verdict.Red);
        Assert.Null(verdict.TestCommit);
        var subjects = TestGitFixture.Git(repoDir, "log", "--format=%s", $"{startHead}..HEAD").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("test(app): Fix the test's synchronization", Assert.Single(subjects));
    }

    [Fact]
    public void ATaskThatNamesOnlyTests_IsRefused_WhenAProductionFileChanged()
    {
        using var tmp = new TempDir("hoshin-f6-prod-");
        var repoDir = InitRepo(tmp, """["test/t1.test.mjs"]""");
        var (repo, _, _) = Issue(repoDir);

        TestGitFixture.Write(Path.Combine(repoDir, "test", "t1.test.mjs"), PassingTest + "\n");
        TestGitFixture.Write(Path.Combine(repoDir, "src", "app.mjs"), "export const x = 1;\nexport const y = 2;\n");
        var verdict = TestServices.WorkflowRunner.EvaluateAndCommitTask(repo, TestServices.ReadState(repo)!, "T1", 1);

        Assert.False(verdict.Passed);
        Assert.Contains(verdict.Reasons, r => r.Contains("changes only tests", StringComparison.Ordinal) && r.Contains("src/app.mjs", StringComparison.Ordinal));
    }

    [Fact]
    public void ATaskThatNamesOnlyTests_IsRefused_WhenItsTestFails()
    {
        using var tmp = new TempDir("hoshin-f6-red-");
        var repoDir = InitRepo(tmp, """["test/t1.test.mjs"]""");
        var (repo, _, _) = Issue(repoDir);

        TestGitFixture.Write(Path.Combine(repoDir, "test", "t1.test.mjs"), PassingTest.Replace("assert.equal(x, 1)", "assert.equal(x, 2)", StringComparison.Ordinal));
        var verdict = TestServices.WorkflowRunner.EvaluateAndCommitTask(repo, TestServices.ReadState(repo)!, "T1", 1);

        Assert.False(verdict.Passed);
        Assert.Contains(verdict.Reasons, r => r.StartsWith("green:", StringComparison.Ordinal));
    }

    [Fact]
    public void ATaskThatAlsoNamesAProductionFile_StillNeedsAProductionChange()
    {
        using var tmp = new TempDir("hoshin-f6-mixed-");
        var repoDir = InitRepo(tmp, """["test/t1.test.mjs", "src/app.mjs"]""");
        var (repo, _, _) = Issue(repoDir);

        TestGitFixture.Write(Path.Combine(repoDir, "test", "t1.test.mjs"), PassingTest + "\n");
        var verdict = TestServices.WorkflowRunner.EvaluateAndCommitTask(repo, TestServices.ReadState(repo)!, "T1", 1);

        Assert.False(verdict.Passed);
        Assert.Contains(verdict.Reasons, r => r.Contains("no production file", StringComparison.Ordinal));
    }

    [Fact]
    public void TheBrief_SaysTheTaskChangesOnlyTests()
    {
        using var tmp = new TempDir("hoshin-f6-brief-");
        var repoDir = InitRepo(tmp, """["test/t1.test.mjs"]""");
        var repo = TestServices.FindRepo(repoDir)!;
        var step = Assert.IsType<Implement>(WorkflowEngine.Next(TestServices.ReadState(repo)!));

        Assert.Contains("changes only tests", step.Agent.Brief, StringComparison.Ordinal);
        Assert.DoesNotContain("then implement the production change", step.Agent.Brief, StringComparison.Ordinal);
    }

    [Fact]
    public void TheBuildLog_RecordsRedAsNotObserved_ForATestOnlyTask()
    {
        var task = new WorkflowTask("T1", "Fix", "", ["node", "--test", "test/t1.test.mjs"], Files: ["test/t1.test.mjs"]);

        Assert.Equal(RedGreenPolicy.TestOnlyRedSummary, BuildLogWriter.RedValueFor(task, RedGreenPolicy.TestOnlyRedSummary));
        Assert.Equal("observed", BuildLogWriter.RedValueFor(task, "observed: failed as expected at abc1234"));
    }
}
