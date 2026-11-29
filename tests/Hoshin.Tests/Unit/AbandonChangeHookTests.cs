using System.Text.Json;
using Hoshin.Cli.Hooks;
using Hoshin.Workflow.Engine;
using Hoshin.Workflow.Hosting;
using Xunit;

namespace Hoshin.Tests.Unit;

/// <summary>D15: abandon discards a change with work in it, clears hoshin's state for it, and prints how to recover.</summary>
public sealed class AbandonChangeHookTests
{
    private const string Change = "2026-11-22-add-login";
    private const string Branch = $"change/{Change}";

    [Fact]
    public void AbandonHook_IsTheEngineers_DiscardsTheChangesWork_AndPrintsHowToBringTheBranchBack()
    {
        using var tmp = new TempDir("hoshin-abandon-");
        var (repoDir, copy, hooks) = StartChange(tmp);
        var common = Path.Combine(repoDir, ".git", "hoshin");
        var ledger = Path.Combine(common, "demo", Change);
        var otherLedger = Path.Combine(common, "demo", "2026-11-21-other");
        Directory.CreateDirectory(ledger);
        Directory.CreateDirectory(otherLedger);
        File.WriteAllText(Path.Combine(ledger, "app.json"), "{}");
        File.WriteAllText(Path.Combine(otherLedger, "app.json"), "{}");
        Assert.True(File.Exists(Path.Combine(common, "step.json")), "the started change has a step");

        // Work in the copy: a commit on the change branch and an uncommitted file.
        TestGitFixture.Write(Path.Combine(copy, "src", "login.mjs"), "export const login = 1;\n");
        TestGitFixture.Git(copy, "add", "--", "src/login.mjs");
        TestGitFixture.Git(copy, "commit", "-q", "-m", "feat(demo): login by hand");
        var tip = TestGitFixture.Git(copy, "rev-parse", "HEAD").Trim();
        TestGitFixture.Write(Path.Combine(copy, "draft.md"), "unsaved\n");

        var (modelOut, _) = hooks.HookOrchestrator.HandleStart(ModelStart(repoDir, "abandon"), rolesRoot: null);
        Assert.Contains("Only the engineer", ExtractContext(modelOut));
        Assert.True(Directory.Exists(copy));

        var (insideOut, _) = hooks.HookOrchestrator.HandleStart(UserStart(copy, "abandon"), rolesRoot: null);
        Assert.Contains("runs inside the change's copy", ExtractContext(insideOut));
        Assert.True(Directory.Exists(copy));

        var (output, _) = hooks.HookOrchestrator.HandleStart(UserStart(repoDir, "abandon"), rolesRoot: null);
        var context = ExtractContext(output);
        Assert.Contains($"`{Change}` is abandoned", context);
        Assert.Contains($"git branch {Branch} {tip}", context);
        Assert.Contains("draft.md", context);

        Assert.False(Directory.Exists(copy), "the copy was kept");
        Assert.Equal("", TestGitFixture.Git(repoDir, "branch", "--list", Branch).Trim());
        Assert.False(Directory.Exists(ledger), "the change's ledger was kept");
        Assert.True(Directory.Exists(otherLedger), "another change's ledger was removed");
        Assert.False(File.Exists(Path.Combine(common, "step.json")), "the change's step was kept");
        Assert.False(File.Exists(Path.Combine(common, "run.json")), "the change's run was kept");

        // The printed tip brings the branch back.
        TestGitFixture.Git(repoDir, "branch", Branch, tip);
        Assert.Contains("feat(demo): login by hand", TestGitFixture.Git(repoDir, "log", "-1", "--format=%s", Branch));
    }

    private static (string RepoDir, string Copy, Hoshin.Cli.HookServices Hooks) StartChange(TempDir tmp)
    {
        var wsDir = Path.Combine(tmp.Path, "ws");
        var repoDir = Path.Combine(wsDir, "repo");
        TestGitFixture.InitRepo(repoDir, new Dictionary<string, string>
        {
            [".hoshin.json"] = """
                {
                  "version": 1,
                  "layout": "single-repo",
                  "systems": { "demo": { "apps": { "app": "." } } }
                }
                """,
            ["README.md"] = "# demo\n",
        });

        var services = new HoshinServices(
            TestServices.SchemaValidator,
            TestServices.CommandRunner,
            TestServices.Git,
            TestServices.PullRequests,
            new FixedTimeProvider(new DateTimeOffset(2026, 11, 22, 12, 0, 0, TimeSpan.Zero)),
            TestServices.FileSystem);
        var hooks = new Hoshin.Cli.HookServices(services);
        var (started, _) = hooks.HookOrchestrator.HandleStart(UserStart(repoDir, "intent", "add-login"), rolesRoot: null);
        Assert.Contains($"# The intent for change {Change}", ExtractContext(started));
        var copy = Path.Combine(wsDir, ".hoshin", "copies", Change);
        Assert.True(Directory.Exists(copy));
        return (repoDir, copy, hooks);
    }

    private static NormalizedHookEvent UserStart(string cwd, string skill, string args = "") =>
        TestServices.HookAdapter.Parse(JsonSerializer.Serialize(new
        {
            hook_event_name = "UserPromptExpansion",
            cwd,
            session_id = "s-abandon",
            command_name = $"hoshin:{skill}",
            command_args = args,
            prompt = string.IsNullOrWhiteSpace(args) ? $"/hoshin:{skill}" : $"/hoshin:{skill} {args}",
        }));

    private static NormalizedHookEvent ModelStart(string cwd, string skill) =>
        TestServices.HookAdapter.Parse(JsonSerializer.Serialize(new
        {
            hook_event_name = "PostToolUse",
            cwd,
            session_id = "s-abandon",
            tool_name = "Skill",
            tool_input = new { skill = $"hoshin:{skill}", args = "" },
        }));

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static string ExtractContext(string? output)
    {
        Assert.False(string.IsNullOrWhiteSpace(output));
        return JsonDocument.Parse(output!).RootElement
            .GetProperty("hookSpecificOutput")
            .GetProperty("additionalContext")
            .GetString()!;
    }
}
