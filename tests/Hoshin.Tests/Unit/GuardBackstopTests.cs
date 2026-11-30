using System.Text.Json;
using Hoshin.Workflow.Engine;
using Xunit;

namespace Hoshin.Tests.Unit;

/// <summary>
/// D13, as cut in 4b: the guard keeps the rules nothing else catches and the rules that run the verdict's own check
/// earlier; it drops the rules that refused more than the verdict would. Each dropped rule has a backstop here, or a named
/// one elsewhere: a commit by hand is failed by the head guard
/// (<see cref="GuardBypassAndHeadEnforcementTests.EvaluateAndCommitTask_FailsWithoutCommitting_WhenHeadMovedOutsideWorkflow"/>).
/// </summary>
public sealed class GuardBackstopTests
{
    [Theory]
    [InlineData("git add src/math.mjs")]
    [InlineData("git checkout -- src/math.mjs")]
    [InlineData("git stash")]
    [InlineData("git commit -qam wip")]
    [InlineData("cat .agents/notes.md > out.txt")]
    public void Guard_AllowsDuringABuild_WhatOnlyTheVerdictJudges(string command)
    {
        using var fixture = BuildFixture.Create();
        Assert.Null(fixture.Guard("Bash", new { command }));
    }

    [Fact]
    public void Guard_AllowsAProductionEditBeforeAnyTest()
    {
        using var fixture = BuildFixture.Create();
        Assert.Null(fixture.Guard("Write", new { file_path = Path.Combine(fixture.RepoDir, "src", "math.mjs"), content = "x" }));
    }

    [Theory]
    [InlineData("rm .git/hoshin/run.json")]
    [InlineData("cd .git && cd hoshin && rm run.json")]
    [InlineData("rm -r \"$(git rev-parse --git-common-dir)/hoshin\"")]
    [InlineData("cp ledger.json .git/hoshin/ledger.json")]
    [InlineData("echo x > .git/info/exclude")]
    [InlineData("rm -rf .git/hooks")]
    [InlineData("git push")]
    [InlineData("echo '{}' > .hoshin.json")]
    public void Guard_StillDeniesWhatNothingElseCatches(string command)
    {
        using var fixture = BuildFixture.Create();
        Assert.NotNull(fixture.Guard("Bash", new { command }));
    }

    [Theory]
    [InlineData(".agents/notes.md")]
    [InlineData(".git/config")]
    [InlineData(".hoshin/plan.md")]
    public void Guard_StillDeniesAWriteTheVerdictWouldRefuseOrCannotSee(string relative)
    {
        using var fixture = BuildFixture.Create();
        Assert.NotNull(fixture.Guard("Write", new { file_path = Path.Combine(fixture.RepoDir, relative), content = "x" }));
    }

    /// <summary>Backstop for dropping the shell regex over .agents/ and .claude-plugin/: the verdict refuses the change.</summary>
    [Fact]
    public void Verdict_RefusesAProtectedFolderChange_TheShellRuleNoLongerStops()
    {
        using var fixture = BuildFixture.Create();
        fixture.WriteWork(passesWithoutProduction: false);
        TestGitFixture.Write(Path.Combine(fixture.RepoDir, ".agents", "notes.md"), "written through a shell\n");

        var verdict = fixture.Judge();

        Assert.False(verdict.Passed);
        Assert.Contains(verdict.Reasons, r => r.StartsWith("protected: modified protected workflow files", StringComparison.Ordinal) && r.Contains(".agents/", StringComparison.Ordinal));
    }

    /// <summary>Backstop for dropping the write-order rule: what it protected is that the test fails without the change, which the verdict's Red proves.</summary>
    [Fact]
    public void Verdict_FailsATestThatPassesWithoutTheProductionChange()
    {
        using var fixture = BuildFixture.Create();
        fixture.WriteWork(passesWithoutProduction: true);

        var verdict = fixture.Judge();

        Assert.False(verdict.Passed);
        Assert.Contains(verdict.Reasons, r => r.StartsWith("red:", StringComparison.Ordinal));
    }

    private sealed class BuildFixture : IDisposable
    {
        private readonly TempDir _tmp;

        private BuildFixture(TempDir tmp, string repoDir, WorkflowRepo repo)
        {
            _tmp = tmp;
            RepoDir = repoDir;
            Repo = repo;
        }

        public string RepoDir { get; }

        public WorkflowRepo Repo { get; }

        public static BuildFixture Create()
        {
            var tmp = new TempDir("hoshin-backstop-");
            var repoDir = Path.Combine(tmp.Path, "repo");
            TestGitFixture.InitRepo(repoDir, new Dictionary<string, string>
            {
                ["src/math.mjs"] = "export function add(a, b) { return a + b; }\n",
                [".hoshin/change.jsonc"] = """
                    { "version": 1, "change": "backstop", "type": "feat", "scope": "sec", "base": "main" }
                    """,
                [".hoshin/plan.md"] = """
                    ```jsonc
                    { "layout": 2, "system": "sec", "status": "accepted" }
                    ```

                    # Plan: Backstop

                    ## Tasks

                    ### T1: Add subtract

                    ```jsonc
                    { "id": "T1", "kind": "red-green", "creates": ["test/t1.test.mjs"], "updates": ["src/math.mjs"], "repo": "repo", "test": ["node", "--test", "test/t1.test.mjs"] }
                    ```

                    #### Change
                    Add `sub(a, b)`.

                    #### Tests
                    Verify `sub(5, 2) === 3`.
                    """,
            });

            var repo = TestServices.FindRepo(repoDir)!;
            repo.WriteRunMarker(new RunMarker(DateTimeOffset.UtcNow, "s1", "claude-code", repo.ChangeFolder));
            var state = TestServices.ReadState(repo)!;
            TestServices.WorkflowRunner.Issue(repo, state, Assert.IsType<Implement>(WorkflowEngine.Next(state)), "s1");
            return new BuildFixture(tmp, repoDir, repo);
        }

        public string? Guard(string tool, object input) =>
            TestServices.EvaluateGuard(TestServices.HookAdapter.Parse(JsonSerializer.Serialize(new
            {
                hook_event_name = "PreToolUse",
                cwd = RepoDir,
                session_id = "s1",
                tool_name = tool,
                tool_input = input,
            }))).Reason;

        public void WriteWork(bool passesWithoutProduction)
        {
            var assertion = passesWithoutProduction ? "assert.equal(add(5, 2), 7)" : "assert.equal(sub(5, 2), 3)";
            var import = passesWithoutProduction ? "add" : "sub";
            TestGitFixture.Write(
                Path.Combine(RepoDir, "test", "t1.test.mjs"),
                $"import test from 'node:test';\nimport assert from 'node:assert/strict';\nimport {{ {import} }} from '../src/math.mjs';\ntest('t1', () => {assertion});\n");
            TestGitFixture.Write(
                Path.Combine(RepoDir, "src", "math.mjs"),
                "export function add(a, b) { return a + b; }\nexport function sub(a, b) { return a - b; }\n");
        }

        public WorkflowVerdict Judge() => TestServices.WorkflowRunner.EvaluateAndCommitTask(Repo, TestServices.ReadState(Repo)!, "T1", 1);

        public void Dispose() => _tmp.Dispose();
    }
}
