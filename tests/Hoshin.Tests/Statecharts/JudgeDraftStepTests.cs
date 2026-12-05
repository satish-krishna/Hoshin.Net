using System.Text.Json.Nodes;
using Hoshin.Tests.Unit;
using Hoshin.Workflow.Changes;
using Hoshin.Workflow.Common;
using Hoshin.Workflow.Documents;
using Hoshin.Workflow.Engine;
using Hoshin.Workflow.Git;
using Hoshin.Workflows.Activities;
using Hoshin.Workflows.Git;
using Hoshin.Workflows.Steps;
using Xunit;

namespace Hoshin.Tests.Statecharts;

/// <summary>The judge after the draft run: validate the three documents in the working tree, then commit them once on the master branch.</summary>
public sealed class JudgeDraftStepTests : IDisposable
{
    private const string ChangeDir = "intent/demo/greeting";
    private const string Subject = "docs(greeting): draft intent, spec and plan";

    private const string Intent = TestGitFixture.IntentText + """


        ## Problem

        Nobody is greeted.

        ## Proposed outcome

        Everybody is greeted.

        ## Affected users and systems

        Visitors.

        ## Constraints

        None.

        ## Decisions

        None.

        ## Open questions

        None.
        """;

    private const string Spec = """
        ```jsonc
        { "layout": 2, "system": "demo" }
        ```

        # Spec

        ```gherkin
        Feature: Greeting
          @R1 @from:outcome-1
          Rule: The engineer sees a greeting
            @R1.1
            Scenario: A greeting after a build
              Given a build
              Then the engineer sees the greeting
        ```
        """;

    private const string PlanTemplate = """
        ```jsonc
        { "layout": 2, "system": "demo" }
        ```

        # Plan: Greeting

        ## Tasks

        ### T1: Greet

        ```jsonc
        { "id": "T1", "kind": "red-green", "creates": ["tests/Greeter1Tests.cs"], "updates": ["config/app.json"], "repo": "app",
          "test": ["dotnet", "test", "tests/Greeter1Tests.cs"], "depends_on": [], "covers": ["@COVERS@"] }
        ```

        #### Change

        Greet.

        #### Tests

        Test it first.
        """;

    private readonly TempDir _tmp = new("hoshin-judgedraft-");
    private readonly ProcessGitClient _client = new(new ProcessCommandRunner());
    private readonly ChangeGit _git;
    private readonly DraftJudge _judge;
    private readonly string _master;
    private readonly string _product;

    public JudgeDraftStepTests()
    {
        _git = new ChangeGit(_client, _client, _client, _client);
        _judge = new DraftJudge(_git, _client, new PlanBaseRules(_client, _client, _client, new PhysicalFileSystem()), TestServices.IntentReader, TestServices.SpecReader, TestServices.PlanReader, new CrossChecker());
        _master = TestGitFixture.InitRepo(Path.Combine(_tmp.Path, "master"), new Dictionary<string, string> { ["README.md"] = "# master\n" });
        _product = TestGitFixture.InitRepo(Path.Combine(_tmp.Path, "app"), new Dictionary<string, string> { ["config/app.json"] = "{}\n" });
        WriteDocs();
    }

    public void Dispose() => _tmp.Dispose();

    private void WriteDocs(string? plan = null, string? spec = null)
    {
        TestGitFixture.Write(Path.Combine(_master, ChangeDir, "intent.md"), Intent);
        TestGitFixture.Write(Path.Combine(_master, ChangeDir, "spec.md"), spec ?? Spec);
        TestGitFixture.Write(Path.Combine(_master, ChangeDir, "plan.md"), plan ?? PlanTemplate.Replace("@COVERS@", "R1.1", StringComparison.Ordinal));
    }

    private ActivityContext Context(string? runKey = "greeting-draft-0-0-3")
    {
        var data = new JsonObject
        {
            ["system"] = "demo",
            ["masterRepo"] = _master,
            ["masterBranch"] = "main",
            ["changeDir"] = ChangeDir,
            ["repo"] = _product,
            ["branch"] = "fix/greeting",
            ["base"] = "main",
        };
        if (runKey is not null)
        {
            data["run"] = new JsonObject { ["key"] = runKey };
            data["kata"] = new JsonObject { ["key"] = runKey, ["asked"] = true };
        }

        return new ActivityContext("greeting", 4, "judgeDraft", data);
    }

    private int Commits() => int.Parse(TestGitFixture.Git(_master, "rev-list", "--count", "HEAD"), System.Globalization.CultureInfo.InvariantCulture);

    private static string[] ProblemsOf(ActivityResult r) => [.. r.Payload!["problems"]!.AsArray().Select(n => n!.GetValue<string>())];

    [Fact]
    public void Valid_draft_is_committed_once()
    {
        var before = Commits();

        var first = _judge.Judge(Context());
        var afterFirst = Commits();
        var second = _judge.Judge(Context());

        Assert.Equal("draft.drafted", first.Event);
        Assert.Empty(ProblemsOf(first));
        Assert.Equal("greeting-draft-0-0-3", first.Payload!["judgedKey"]!.GetValue<string>());
        Assert.Equal(before + 1, afterFirst);
        Assert.Equal(afterFirst, Commits());
        Assert.Equal("draft.drafted", second.Event);
        Assert.Equal(Subject, TestGitFixture.Git(_master, "log", "-1", "--format=%s"));
        Assert.Equal(3, TestGitFixture.Git(_master, "show", "--name-only", "--format=", "HEAD").Split('\n').Length);
        Assert.Empty(_client.DirtyPaths(_master));
    }

    [Fact]
    public void Master_checkout_on_another_branch_is_step_error()
    {
        TestGitFixture.Git(_master, "checkout", "-q", "-b", "elsewhere");
        var before = Commits();

        var ex = Assert.Throws<InvalidOperationException>(() => _judge.Judge(Context()));

        Assert.Contains("elsewhere", ex.Message, StringComparison.Ordinal);
        Assert.Contains("main", ex.Message, StringComparison.Ordinal);
        Assert.Equal(before, Commits());
    }

    [Fact]
    public void Invalid_plan_reports_problems_and_commits_nothing()
    {
        WriteDocs(plan: "# Plan\n\nno front matter\n");
        var before = Commits();

        var result = _judge.Judge(Context());

        Assert.Equal("draft.invalid", result.Event);
        Assert.NotEmpty(ProblemsOf(result));
        Assert.Contains(ProblemsOf(result), p => p.Contains("plan.md", StringComparison.Ordinal));
        Assert.Equal("greeting-draft-0-0-3", result.Payload!["judgedKey"]!.GetValue<string>());
        Assert.Equal(before, Commits());
    }

    [Fact]
    public void Cross_check_failure_is_a_problem()
    {
        WriteDocs(plan: PlanTemplate.Replace("@COVERS@", "R9.9", StringComparison.Ordinal));
        var before = Commits();

        var result = _judge.Judge(Context());

        Assert.Equal("draft.invalid", result.Event);
        Assert.Contains(ProblemsOf(result), p => p.Contains("R9.9", StringComparison.Ordinal));
        Assert.Equal(before, Commits());
    }

    [Fact]
    public void Missing_document_is_a_problem()
    {
        File.Delete(Path.Combine(_master, ChangeDir, "spec.md"));

        var result = _judge.Judge(Context());

        Assert.Equal("draft.invalid", result.Event);
        Assert.Contains(ProblemsOf(result), p => p.Contains("spec.md", StringComparison.Ordinal));
    }

    [Fact]
    public void Path_missing_on_the_base_branch_is_a_problem()
    {
        WriteDocs(plan: PlanTemplate.Replace("@COVERS@", "R1.1", StringComparison.Ordinal).Replace("config/app.json", "config/missing.json", StringComparison.Ordinal));

        var result = _judge.Judge(Context());

        Assert.Equal("draft.invalid", result.Event);
        Assert.Contains(ProblemsOf(result), p => p.Contains("config/missing.json", StringComparison.Ordinal));
    }

    private static string Task(int n, string repo = "app", string covers = "", string kind = "red-green") =>
        $$"""

        ### T{{n}}: Step {{n}}

        ```jsonc
        { "id": "T{{n}}", "kind": "{{kind}}", "creates": ["tests/Greeter{{n}}Tests.cs"], "updates": ["config/app.json"], "repo": "{{repo}}",
          "test": ["dotnet", "test", "tests/Greeter{{n}}Tests.cs"], "depends_on": [], "covers": [{{covers}}] }
        ```

        #### Change

        Step.

        #### Tests

        Test it first.
        """;

    [Fact]
    public void Plan_with_four_tasks_is_invalid_and_commits_nothing()
    {
        WriteDocs(plan: PlanTemplate.Replace("@COVERS@", "R1.1", StringComparison.Ordinal) + Task(2) + Task(3) + Task(4));
        var before = Commits();

        var result = _judge.Judge(Context());

        Assert.Equal("draft.invalid", result.Event);
        Assert.Contains(ProblemsOf(result), p => p.Contains("allows at most 3 tasks", StringComparison.Ordinal));
        Assert.Equal(before, Commits());
    }

    [Fact]
    public void A_docs_task_is_refused_by_the_statechart_light_track()
    {
        WriteDocs(plan: PlanTemplate.Replace("@COVERS@", "R1.1", StringComparison.Ordinal) + Task(2, kind: "docs").Replace("\"creates\": [\"tests/Greeter2Tests.cs\"], ", string.Empty, StringComparison.Ordinal).Replace("\"test\": [\"dotnet\", \"test\", \"tests/Greeter2Tests.cs\"], ", string.Empty, StringComparison.Ordinal));
        var before = Commits();

        var result = _judge.Judge(Context());

        Assert.Equal("draft.invalid", result.Event);
        Assert.Contains(ProblemsOf(result), p => p.Contains("task T2 is docs; the statechart light track builds red-green tasks only for now", StringComparison.Ordinal));
        Assert.Equal(before, Commits());
    }

    [Fact]
    public void Plan_across_two_repositories_is_invalid_and_commits_nothing()
    {
        WriteDocs(plan: PlanTemplate.Replace("@COVERS@", "R1.1", StringComparison.Ordinal) + Task(2, repo: "other"));
        var before = Commits();

        var result = _judge.Judge(Context());

        Assert.Equal("draft.invalid", result.Event);
        Assert.Contains(ProblemsOf(result), p => p.Contains("must touch a single repository, found: app, other", StringComparison.Ordinal));
        Assert.Equal(before, Commits());
    }

    [Fact]
    public void Configured_test_patterns_in_the_marker_are_honored()
    {
        TestGitFixture.Write(Path.Combine(_master, ".hoshin.json"), """{ "testPatterns": ["elsewhere/**"] }""");

        var result = _judge.Judge(Context());

        Assert.Equal("draft.invalid", result.Event);
        Assert.Contains(ProblemsOf(result), p => p.Contains("lists no test path", StringComparison.Ordinal));
    }

    [Fact]
    public void Only_the_three_documents_are_committed()
    {
        TestGitFixture.Write(Path.Combine(_master, ChangeDir, "notes.txt"), "scratch\n");
        var before = Commits();

        var result = _judge.Judge(Context());

        Assert.Equal("draft.invalid", result.Event);
        Assert.Contains(ProblemsOf(result), p => p.Contains("notes.txt", StringComparison.Ordinal));
        Assert.Equal(before, Commits());
    }

    [Fact]
    public void Stray_file_does_not_block_the_documents_from_a_later_valid_run()
    {
        var stray = Path.Combine(_master, ChangeDir, "notes.txt");
        TestGitFixture.Write(stray, "scratch\n");
        Assert.Equal("draft.invalid", _judge.Judge(Context()).Event);
        File.Delete(stray);

        var result = _judge.Judge(Context());

        Assert.Equal("draft.drafted", result.Event);
        Assert.Equal(["intent.md", "plan.md", "spec.md"], TestGitFixture.Git(_master, "show", "--name-only", "--format=", "HEAD").Split('\n').Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Edited_documents_after_a_commit_are_committed_again()
    {
        _judge.Judge(Context());
        var committed = Commits();
        TestGitFixture.Write(Path.Combine(_master, ChangeDir, "intent.md"), Intent.Replace("Nobody is greeted.", "Nobody is greeted by name.", StringComparison.Ordinal));

        var result = _judge.Judge(Context());

        Assert.Equal("draft.drafted", result.Event);
        Assert.Equal(committed + 1, Commits());
    }

    [Fact]
    public void Without_a_run_key_the_judged_key_is_null()
    {
        var result = _judge.Judge(Context(runKey: null));

        Assert.Equal("draft.drafted", result.Event);
        Assert.Null(result.Payload!["judgedKey"]);
    }
}
