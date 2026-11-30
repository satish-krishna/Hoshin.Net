using System.Text.Json;
using Xunit;

namespace Hoshin.Tests.Unit;

/// <summary>
/// Real run 1, F3, end to end. In the single-repo layout the session runs in the master while the change is built in
/// its copy, <c>&lt;workspace&gt;/.hoshin/copies/&lt;change&gt;</c>. The guard, called exactly as Claude Code calls it
/// from that session, must let the build write its files in the copy, by file tool and by shell, and still refuse the
/// protected paths.
/// </summary>
public sealed class GuardSingleRepoCopyTests
{
    private const string Session = "single-repo-build";

    private sealed record Build(TempDir Temp, string Master, string Copy, string ChangeFolder) : IDisposable
    {
        public void Dispose() => Temp.Dispose();
    }

    private static Build StartBuild()
    {
        var tmp = new TempDir("hoshin-f3-");
        var master = Path.Combine(tmp.Path, "shop");
        TestGitFixture.InitRepo(master, new Dictionary<string, string>
        {
            [".hoshin.json"] = """
                { "version": 1, "layout": "single-repo", "systems": { "shop": { "apps": { "app": "app" } } } }
                """,
            ["app/src/calc.mjs"] = "export const add = (a, b) => a + b;\n",
        });

        var started = TestServices.Default.ChangeStarter.StartFromHook(master, "intent", "add-mul");
        Assert.True(started.Ok, started.Error);
        Assert.StartsWith(Path.Combine(tmp.Path, ".hoshin", "copies"), started.CopyRoot!, StringComparison.OrdinalIgnoreCase);
        SeedAcceptedPlan(started.CopyRoot!, started.ChangeFolder!, started.ChangeName!);

        var (startOut, _) = TestServices.HookOrchestrator.HandleStart(
            TestServices.HookAdapter.Parse(JsonSerializer.Serialize(new
            {
                hook_event_name = "UserPromptExpansion",
                session_id = Session,
                cwd = master,
                command_name = "hoshin:build",
                command_args = "",
                prompt = "/hoshin:build",
            })),
            rolesRoot: null);
        Assert.Contains("T1", startOut ?? "", StringComparison.Ordinal);

        return new Build(tmp, master, started.CopyRoot!, started.ChangeFolder!);
    }

    private static string? Guard(Build b, string tool, object input) =>
        TestServices.EvaluateGuard(TestServices.HookAdapter.Parse(JsonSerializer.Serialize(new
        {
            hook_event_name = "PreToolUse",
            session_id = Session,
            cwd = b.Master,
            tool_name = tool,
            tool_input = input,
        }))).Reason;

    [Fact]
    public void FromTheMaster_TheBuildWritesItsTestInTheCopy_WithAFileTool()
    {
        using var b = StartBuild();
        var test = Path.Combine(b.Copy, "app", "test", "calc.test.mjs");

        Assert.Null(Guard(b, "Write", new { file_path = test, content = "x" }));
        Assert.Null(Guard(b, "Edit", new { file_path = test, old_string = "x", new_string = "y" }));
    }

    [Fact]
    public void FromTheMaster_TheBuildWritesItsTestInTheCopy_WithTheShell()
    {
        using var b = StartBuild();
        var test = Path.Combine(b.Copy, "app", "test", "calc.test.mjs");

        Assert.Null(Guard(b, "Bash", new { command = $"mkdir -p \"{Path.GetDirectoryName(test)}\" && echo x > \"{test}\"" }));
        Assert.Null(Guard(b, "Bash", new { command = $"cd \"{b.Copy}\" && node --test app/test/calc.test.mjs" }));
    }

    [Fact]
    public void FromTheMaster_TheProtectedPathsInTheCopyAndTheRunStateAreStillRefused()
    {
        using var b = StartBuild();

        Assert.NotNull(Guard(b, "Write", new { file_path = Path.Combine(b.ChangeFolder, "plan.md"), content = "x" }));
        Assert.NotNull(Guard(b, "Write", new { file_path = Path.Combine(b.Copy, ".hoshin.json"), content = "x" }));
        Assert.NotNull(Guard(b, "Write", new { file_path = Path.Combine(b.Master, ".git", "hoshin", "run.json"), content = "x" }));
        Assert.NotNull(Guard(b, "Bash", new { command = $"echo x > \"{Path.Combine(b.ChangeFolder, "plan.md")}\"" }));
        Assert.NotNull(Guard(b, "Bash", new { command = $"rm \"{Path.Combine(b.Master, ".git", "hoshin", "step.json")}\"" }));
        Assert.NotNull(Guard(b, "Bash", new { command = $"cd \"{b.Copy}\" && git push" }));

        // A commit by hand is the head guard's to fail at the verdict (D13), not the guard's.
        Assert.Null(Guard(b, "Bash", new { command = $"cd \"{b.Copy}\" && git commit -m manual" }));
    }

    private static void SeedAcceptedPlan(string copyRoot, string changeFolder, string changeName)
    {
        TestGitFixture.Write(
            Path.Combine(changeFolder, "intent.md"),
            """
            ```jsonc
            { "title": "Add mul", "system": "shop", "author": "Pat", "date": "2026-11-28", "status": "accepted", "scope": "shop" }
            ```

            # Intent: Add mul
            """);
        TestGitFixture.Git(copyRoot, "add", ".");
        TestGitFixture.Git(copyRoot, "commit", "-q", "-m", $"docs(shop): accept intent {changeName}", "-m", "Generated-By: hoshin");
        var intentSha = TestGitFixture.Git(copyRoot, "rev-parse", "HEAD");

        TestGitFixture.Write(
            Path.Combine(changeFolder, "spec.md"),
            $$"""
            ```jsonc
            { "layout": 2, "system": "shop", "status": "accepted", "source_intent_commit": "{{intentSha}}" }
            ```

            # Spec: Add mul

            ```gherkin
            Feature: Add mul

              @R1 @from:intent
              Rule: Calculator multiplies

                @R1.1
                Scenario: Three times four
                  Given 3 and 4
                  When multiplied
                  Then 12
            ```
            """);
        TestGitFixture.Git(copyRoot, "add", ".");
        TestGitFixture.Git(copyRoot, "commit", "-q", "-m", $"docs(shop): accept spec {changeName}", "-m", "Generated-By: hoshin");
        var specSha = TestGitFixture.Git(copyRoot, "rev-parse", "HEAD");

        TestGitFixture.Write(
            Path.Combine(changeFolder, "plan.md"),
            $$"""
            ```jsonc
            { "layout": 2, "system": "shop", "status": "accepted", "source_spec_commit": "{{specSha}}" }
            ```

            # Plan: Add mul

            ## Tasks

            ### T1: Multiply

            ```jsonc
            { "id": "T1", "kind": "red-green", "updates": ["app/test/calc.test.mjs"], "repo": "app", "depends_on": [], "covers": ["R1.1"], "test": ["node", "--test", "app/test/calc.test.mjs"] }
            ```

            #### Change

            Add `mul` to `app/src/calc.mjs`.

            #### Tests

            Test `mul` in `app/test/calc.test.mjs`.
            """);
        TestGitFixture.Git(copyRoot, "add", ".");
        TestGitFixture.Git(copyRoot, "commit", "-q", "-m", $"docs(shop): accept plan {changeName}", "-m", "Generated-By: hoshin");
    }
}
