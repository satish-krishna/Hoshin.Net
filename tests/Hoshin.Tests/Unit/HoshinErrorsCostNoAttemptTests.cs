using Hoshin.Workflow.Engine;
using Xunit;

namespace Hoshin.Tests.Unit;

/// <summary>
/// D15: hoshin's own errors never cost a task an attempt. An exception while a task is judged records no verdict, leaves
/// no commit behind, and keeps the work in the working tree, so the same attempt is judged again.
/// </summary>
public sealed class HoshinErrorsCostNoAttemptTests
{
    [Fact]
    public void AnExceptionBeforeTheCommits_RecordsNoVerdict_AndTheSameAttemptIsJudgedAgain()
    {
        using var tmp = new TempDir("hoshin-errors-before-");
        var (repo, repoDir, start) = IssueTaskWithWork(tmp);
        var throwing = TestServices.CreateWorkflowRunner(commandRunner: new ThrowingRunner(TestServices.AllowListedRunner, _ => true));

        Assert.Throws<IOException>(() => throwing.EvaluateAndCommitTask(repo, TestServices.ReadState(repo)!, "T1", 1));

        AssertNothingRecordedOrCommitted(repo, repoDir, start);
        var verdict = TestServices.WorkflowRunner.EvaluateAndCommitTask(repo, TestServices.ReadState(repo)!, "T1", 1);
        Assert.True(verdict.Passed, string.Join("; ", verdict.Reasons));
    }

    [Fact]
    public void AnExceptionAfterTheCommits_UndoesThem_SoTheRetriedJudgementIsNotAHeadMove()
    {
        using var tmp = new TempDir("hoshin-errors-after-");
        var (repo, repoDir, start) = IssueTaskWithWork(tmp);

        // Green at HEAD runs after hoshin's test and feat commits; it is the call that throws.
        var throwing = TestServices.CreateWorkflowRunner(commandRunner: new ThrowingRunner(
            TestServices.AllowListedRunner,
            cwd => string.Equals(Path.GetFullPath(cwd), Path.GetFullPath(repoDir), StringComparison.OrdinalIgnoreCase)
                && TestGitFixture.Git(repoDir, "log", "-1", "--format=%B").Contains("Plan-Task: T1", StringComparison.Ordinal)));

        Assert.Throws<IOException>(() => throwing.EvaluateAndCommitTask(repo, TestServices.ReadState(repo)!, "T1", 1));

        AssertNothingRecordedOrCommitted(repo, repoDir, start);
        var verdict = TestServices.WorkflowRunner.EvaluateAndCommitTask(repo, TestServices.ReadState(repo)!, "T1", 1);
        Assert.True(verdict.Passed, string.Join("; ", verdict.Reasons));
    }

    private static void AssertNothingRecordedOrCommitted(WorkflowRepo repo, string repoDir, string start)
    {
        Assert.Empty(repo.ReadLedger().WorkflowVerdicts);
        Assert.Equal(start, TestGitFixture.Git(repoDir, "rev-parse", "HEAD").Trim());
        var status = TestGitFixture.Git(repoDir, "status", "--porcelain");
        Assert.Contains("test/", status, StringComparison.Ordinal);
        Assert.Contains("src/math.mjs", status, StringComparison.Ordinal);
        var next = Assert.IsType<Implement>(WorkflowEngine.Next(TestServices.ReadState(repo)!));
        Assert.Equal(1, next.Agent.Attempt);
    }

    private static (WorkflowRepo Repo, string RepoDir, string Start) IssueTaskWithWork(TempDir tmp)
    {
        var repoDir = Path.Combine(tmp.Path, "repo");
        TestGitFixture.InitRepo(repoDir, new Dictionary<string, string>
        {
            ["src/math.mjs"] = "export const x = 1;\n",
            [".hoshin/change.jsonc"] = """
                { "version": 1, "change": "errors", "type": "feat", "scope": "math", "base": "main" }
                """,
            [".hoshin/plan.md"] = """
                ```jsonc
                { "layout": 2, "system": "math", "status": "accepted" }
                ```

                # Plan: Errors

                ## Tasks

                ### T1: Two

                ```jsonc
                { "id": "T1", "repo": "repo", "kind": "red-green", "creates": ["test/t1.test.mjs"], "updates": ["src/math.mjs"], "test": ["node", "--test", "test/t1.test.mjs"] }
                ```

                #### Change
                `x` is 2.

                #### Tests
                `x` is 2.
                """,
        });

        var repo = TestServices.FindRepo(repoDir)!;
        var state = TestServices.ReadState(repo)!;
        TestServices.WorkflowRunner.Issue(repo, state, Assert.IsType<Implement>(WorkflowEngine.Next(state)), "s1");
        TestGitFixture.Write(
            Path.Combine(repoDir, "test", "t1.test.mjs"),
            "import test from 'node:test';\nimport assert from 'node:assert/strict';\nimport { x } from '../src/math.mjs';\ntest('x', () => assert.equal(x, 2));\n");
        TestGitFixture.Write(Path.Combine(repoDir, "src", "math.mjs"), "export const x = 2;\n");
        return (repo, repoDir, TestGitFixture.Git(repoDir, "rev-parse", "HEAD").Trim());
    }

    /// <summary>Runs commands through <paramref name="inner"/>, but throws, as a failing disk or process would, where <paramref name="throwsIn"/> says.</summary>
    private sealed class ThrowingRunner(IAllowListedCommandRunner inner, Func<string, bool> throwsIn) : IAllowListedCommandRunner
    {
        public AllowListedCommandResult Run(
            string workingDirectory,
            IReadOnlyList<string> argv,
            TimeSpan? timeout = null,
            IReadOnlyDictionary<string, string>? extraEnv = null) =>
            throwsIn(workingDirectory)
                ? throw new IOException("the disk went away")
                : inner.Run(workingDirectory, argv, timeout, extraEnv);
    }
}
