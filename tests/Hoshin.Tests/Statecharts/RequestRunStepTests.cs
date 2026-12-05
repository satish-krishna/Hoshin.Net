using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hoshin.Tests.Unit;
using Hoshin.Workflow.Documents;
using Hoshin.Workflow.Git;
using Hoshin.Workflows.Activities;
using Hoshin.Workflows.Briefs;
using Hoshin.Workflows.Contracts;
using Hoshin.Workflows.Git;
using Hoshin.Workflows.Steps;
using NJsonSchema;
using Xunit;

namespace Hoshin.Tests.Statecharts;

/// <summary>The entry of every Kata step: reconcile with git, then request a run the Workbench finds and runs.</summary>
public sealed class RequestRunStepTests : IDisposable
{
    private const string ChangeDir = "intent/demo/greeting";
    private const string Branch = "fix/greeting";
    private static readonly string[] Docs = ["intent", "spec", "plan"];

    private const string Plan = """
        ```jsonc
        { "layout": 2, "system": "demo" }
        ```

        # Plan: Greeting

        ## Tasks

        ### T1: Greet

        ```jsonc
        { "id": "T1", "kind": "red-green", "repo": "app",
          "creates": ["tests/GreeterTests.cs"], "updates": ["src/Greeter.cs"],
          "test": ["dotnet", "test", "tests/GreeterTests.cs"],
          "signatures": ["public string Greet(string name)"] }
        ```

        #### Change

        Greet by name.

        #### Tests

        Greeting a name returns the greeting.

        ### T2: Farewell

        ```jsonc
        { "id": "T2", "kind": "red-green", "repo": "app",
          "creates": ["tests/FarewellTests.cs"], "updates": ["src/Greeter.cs", "docs/greeter.md"],
          "test": ["dotnet", "test", "tests/FarewellTests.cs"] }
        ```

        #### Change

        Say goodbye.

        #### Tests

        Saying goodbye returns the farewell.
        """;

    private readonly TempDir _tmp = new("hoshin-runreq-");
    private readonly ProcessGitClient _client = new(new ProcessCommandRunner());
    private readonly ChangeGit _git;
    private readonly RunRequester _requester;
    private readonly string _master;
    private readonly string _product;

    public RequestRunStepTests()
    {
        _git = new ChangeGit(_client, _client, _client, _client);
        _requester = new RunRequester(new Reconcile(_git), _git, TestServices.PlanReader, new TaskCommits(_client));
        _master = TestGitFixture.InitRepo(
            Path.Combine(_tmp.Path, "master"),
            new Dictionary<string, string>
            {
                [$"{ChangeDir}/intent.md"] = "# intent\n",
                [$"{ChangeDir}/spec.md"] = "# spec\n",
                [$"{ChangeDir}/plan.md"] = Plan,
            });
        _product = TestGitFixture.InitRepo(Path.Combine(_tmp.Path, "app"));
        TestGitFixture.Git(_product, "branch", Branch);
    }

    public void Dispose() => _tmp.Dispose();

    /// <summary>Commits files on the change branch the way the Red judge does: one commit carrying the task's test-step trailers.</summary>
    private void CommitRed(string taskId, params (string Path, string Text)[] files)
    {
        TestGitFixture.Git(_product, "checkout", "-q", Branch);
        foreach (var (path, text) in files)
        {
            TestGitFixture.Write(Path.Combine(_product, path), text);
        }

        TestGitFixture.Git(_product, "add", "-A");
        TestGitFixture.Git(_product, "commit", "-q", "-m", $"test({taskId}): add failing tests", "-m", $"Hoshin-Task: {taskId}\nHoshin-Step: test");
    }

    private ActivityContext Context(string state, int taskIndex = 1, int attempt = 0, long seq = 7, string entity = "greeting", bool accepted = true)
    {
        var data = new JsonObject
        {
            ["system"] = "demo",
            ["masterRepo"] = _master,
            ["masterBranch"] = "main",
            ["changeDir"] = ChangeDir,
            ["repo"] = _product,
            ["branch"] = Branch,
            ["base"] = "main",
            ["request"] = "Make the greeter say goodbye too.",
            ["taskIndex"] = taskIndex,
            ["attempt"] = attempt,
        };
        if (accepted)
        {
            var blobs = new JsonObject();
            foreach (var d in Docs)
            {
                blobs[d] = _git.BlobAt(_master, "main", $"{ChangeDir}/{d}.md");
            }

            data["accepted"] = blobs;
        }

        return new ActivityContext(entity, seq, state, data);
    }

    private static RunRequest RunOf(ActivityResult result)
    {
        Assert.Null(result.Event);
        return result.Payload!["run"]!.Deserialize<RunRequest>(RunContract.Json)!;
    }

    [Fact]
    public void Request_settles_with_a_lowercase_key_and_the_branch_tip()
    {
        var run = RunOf(_requester.Request(Context("writeTests", taskIndex: 1, attempt: 2, seq: 9, entity: "Greeting")));

        Assert.Equal("greeting-writetests-1-2-9", run.Key);
        Assert.Equal(KataStep.WriteTests, run.Step);
        Assert.Equal(_git.Tip(_product, Branch), run.Head);
        Assert.Matches("^[0-9a-f]{40,64}$", run.Head);
    }

    [Fact]
    public void The_wire_form_is_camel_case_with_a_string_step()
    {
        var result = _requester.Request(Context("writeTests"));

        var run = result.Payload!["run"]!.AsObject();
        Assert.Equal("writeTests", run["step"]!.GetValue<string>());
        Assert.Equal(["key", "step", "repo", "branch", "head", "skill", "brief", "denyPaths", "interactive"], run.Select(p => p.Key).ToArray());
    }

    [Fact]
    public void Drift_raises_changedAfterAccept_before_requesting_a_run()
    {
        var ctx = Context("implement");
        TestGitFixture.Commit(_master, new() { [$"{ChangeDir}/plan.md"] = Plan + "\nEdited by hand.\n" });

        var result = _requester.Request(ctx);

        Assert.Equal("draft.changedAfterAccept", result.Event);
        Assert.Null(result.Payload);
    }

    [Theory]
    [InlineData("scaffold")]
    [InlineData("writeTests")]
    [InlineData("implement")]
    [InlineData("review")]
    public void Every_reconciled_kata_step_raises_on_drift(string state)
    {
        var ctx = Context(state);
        TestGitFixture.Commit(_master, new() { [$"{ChangeDir}/spec.md"] = "# spec edited\n" });

        Assert.Equal("draft.changedAfterAccept", _requester.Request(ctx).Event);
    }

    [Fact]
    public void Draft_does_not_reconcile_because_it_rewrites_the_accepted_documents()
    {
        var ctx = Context("draft");
        TestGitFixture.Commit(_master, new() { [$"{ChangeDir}/plan.md"] = Plan + "\nEdited by hand.\n" });

        var run = RunOf(_requester.Request(ctx));

        Assert.Equal(KataStep.Draft, run.Step);
    }

    [Fact]
    public void Only_draft_may_ask()
    {
        var asking = new[] { "draft", "scaffold", "writeTests", "implement", "review" }
            .Where(s => RunOf(_requester.Request(Context(s, accepted: s != "draft"))).Interactive)
            .ToArray();

        Assert.Equal(["draft"], asking);
    }

    [Fact]
    public void Draft_and_review_run_in_the_master_repository()
    {
        foreach (var state in new[] { "draft", "review" })
        {
            var run = RunOf(_requester.Request(Context(state)));

            Assert.Equal(_master, run.Repo);
            Assert.Equal("main", run.Branch);
            Assert.Equal(_git.Tip(_master, "main"), run.Head);
            Assert.Empty(run.DenyPaths);
        }
    }

    [Fact]
    public void Build_steps_run_on_the_change_branch()
    {
        foreach (var state in new[] { "scaffold", "writeTests", "implement" })
        {
            var run = RunOf(_requester.Request(Context(state)));

            Assert.Equal(_product, run.Repo);
            Assert.Equal(Branch, run.Branch);
            Assert.Equal(_git.Tip(_product, Branch), run.Head);
        }
    }

    [Fact]
    public void Skills_follow_the_step_until_the_skill_split_lands()
    {
        Assert.Equal("fix", RunOf(_requester.Request(Context("draft"))).Skill);
        Assert.Equal("implement", RunOf(_requester.Request(Context("scaffold"))).Skill);
        Assert.Equal("implement", RunOf(_requester.Request(Context("writeTests"))).Skill);
        Assert.Equal("implement", RunOf(_requester.Request(Context("implement"))).Skill);
        Assert.Equal("review", RunOf(_requester.Request(Context("review"))).Skill);
    }

    [Fact]
    public void Scaffold_denies_the_tasks_test_files_and_write_tests_its_production_files()
    {
        Assert.Equal(["tests/FarewellTests.cs"], RunOf(_requester.Request(Context("scaffold"))).DenyPaths);
        Assert.Equal(["src/Greeter.cs", "docs/greeter.md"], RunOf(_requester.Request(Context("writeTests"))).DenyPaths);
    }

    [Fact]
    public void Implement_denies_the_test_files_this_and_earlier_tasks_fixed_at_Red()
    {
        CommitRed("T1", ("tests/GreeterTests.cs", "// t1\n"));
        CommitRed("T2", ("tests/FarewellTests.cs", "// t2\n"));
        var second = RunOf(_requester.Request(Context("implement", taskIndex: 1)));
        var first = RunOf(_requester.Request(Context("implement", taskIndex: 0)));

        Assert.Equal(["tests/FarewellTests.cs", "tests/GreeterTests.cs"], second.DenyPaths.Order().ToArray());
        Assert.Equal(["tests/GreeterTests.cs"], first.DenyPaths);
    }

    [Fact]
    public void Implement_denies_an_undeclared_shared_test_fixture_changed_in_the_Red_commit()
    {
        CommitRed("T1", ("tests/GreeterTests.cs", "// t1\n"), ("tests/Support/Fixture.cs", "// shared\n"));

        var run = RunOf(_requester.Request(Context("implement", taskIndex: 0)));

        Assert.Equal(["tests/GreeterTests.cs", "tests/Support/Fixture.cs"], run.DenyPaths.Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void Implement_denies_nothing_before_the_tests_are_committed()
    {
        Assert.Empty(RunOf(_requester.Request(Context("implement", taskIndex: 0))).DenyPaths);
    }

    [Fact]
    public void Relaunch_with_the_same_seq_writes_the_same_request()
    {
        var one = _requester.Request(Context("implement", seq: 11));
        var two = _requester.Request(Context("implement", seq: 11));

        Assert.Equal(one.Payload!.ToJsonString(), two.Payload!.ToJsonString());
        Assert.NotEqual(RunOf(one).Key, RunOf(_requester.Request(Context("implement", seq: 12))).Key);
    }

    [Fact]
    public void A_missing_branch_tip_is_an_error_not_a_null_head()
    {
        var ctx = Context("implement");
        ctx.Data["branch"] = "fix/not-created";

        var ex = Assert.Throws<InvalidOperationException>(() => _requester.Request(ctx));

        Assert.Contains("fix/not-created", ex.Message);
    }

    [Fact]
    public void An_unknown_state_is_an_error()
    {
        Assert.Throws<InvalidOperationException>(() => _requester.Request(Context("judgeGreen")));
    }

    [Fact]
    public void A_task_index_past_the_plan_is_an_error()
    {
        Assert.Throws<InvalidOperationException>(() => _requester.Request(Context("implement", taskIndex: 5)));
    }

    [Fact]
    public void The_plan_is_read_from_git_not_the_working_tree()
    {
        CommitRed("T1", ("tests/GreeterTests.cs", "// t1\n"));
        CommitRed("T2", ("tests/FarewellTests.cs", "// t2\n"));
        var ctx = Context("implement");
        TestGitFixture.Write(Path.Combine(_master, ChangeDir, "plan.md"), "garbage that does not parse");

        Assert.Equal(["tests/FarewellTests.cs", "tests/GreeterTests.cs"], RunOf(_requester.Request(ctx)).DenyPaths.Order().ToArray());
    }

    [Fact]
    public async Task Request_and_outcome_match_their_schemas_and_golden_files()
    {
        foreach (var (file, schemaName, roundTrip) in new (string, string, Func<string, string>)[]
        {
            ("run-request.json", RunContract.RunRequestSchema, t => JsonSerializer.Serialize(JsonSerializer.Deserialize<RunRequest>(t, RunContract.Json), RunContract.Json)),
            ("kata-outcome.json", RunContract.KataOutcomeSchema, t => JsonSerializer.Serialize(JsonSerializer.Deserialize<KataOutcome>(t, RunContract.Json), RunContract.Json)),
        })
        {
            var golden = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Statecharts", "ContractFixtures", file));
            var schema = await JsonSchema.FromJsonAsync(RunContract.ReadSchema(schemaName));

            Assert.Empty(schema.Validate(golden));
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(golden), JsonNode.Parse(roundTrip(golden))), $"{file} does not round-trip through its record");
        }
    }

    [Fact]
    public async Task A_real_request_and_a_null_summary_outcome_match_their_schemas()
    {
        var run = _requester.Request(Context("implement")).Payload!["run"]!.ToJsonString();
        var outcome = JsonSerializer.Serialize(new KataOutcome("k", 1, true, null), RunContract.Json);

        var runSchema = await JsonSchema.FromJsonAsync(RunContract.ReadSchema(RunContract.RunRequestSchema));
        var outcomeSchema = await JsonSchema.FromJsonAsync(RunContract.ReadSchema(RunContract.KataOutcomeSchema));

        Assert.Empty(runSchema.Validate(run));
        Assert.Empty(outcomeSchema.Validate(outcome));
    }

    [Fact]
    public void Briefs_carry_no_permission_rules()
    {
        var plan = TestServices.PlanReader.Read(Plan, "plan.md").Document.Tasks;
        foreach (var (step, state) in new[]
        {
            (KataStep.Draft, "draft"), (KataStep.Scaffold, "scaffold"), (KataStep.WriteTests, "writeTests"),
            (KataStep.Implement, "implement"), (KataStep.Review, "review"),
        })
        {
            var ctx = Context(state, attempt: 1);
            ctx.Data["reviseNote"] = "Cover the empty name.";
            ctx.Data["lastError"] = "the test still fails";
            ctx.Data["problems"] = new JsonArray("the green run failed");
            var brief = RunBriefs.For(step, ctx, step is KataStep.Draft or KataStep.Review ? null : plan[1]);

            Assert.False(string.IsNullOrWhiteSpace(brief), state);
            foreach (var word in new[] { "never commit", "push", "deny", "do not commit", "permission", "next step", "after it", "ask them", "ask the", "ask_user", "ask a question" })
            {
                Assert.DoesNotContain(word, brief, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public void Briefs_name_the_task_and_the_step()
    {
        var plan = TestServices.PlanReader.Read(Plan, "plan.md").Document.Tasks;

        var scaffold = RunBriefs.For(KataStep.Scaffold, Context("scaffold"), plan[0]);
        var tests = RunBriefs.For(KataStep.WriteTests, Context("writeTests"), plan[1]);
        var implement = RunBriefs.For(KataStep.Implement, Context("implement", attempt: 1), plan[1]);
        var draft = RunBriefs.For(KataStep.Draft, Context("draft"), null);

        Assert.Contains("public string Greet(string name)", scaffold);
        Assert.Contains("NotImplementedException", scaffold);
        Assert.Contains("tests/FarewellTests.cs", tests);
        Assert.Contains("dotnet test tests/FarewellTests.cs", implement);
        Assert.Contains("Make the greeter say goodbye too.", draft);
        Assert.Contains($"{ChangeDir}/plan.md", draft);
        Assert.Throws<ArgumentNullException>(() => RunBriefs.For(KataStep.Implement, Context("implement"), null));
    }

    [Fact]
    public async Task The_real_chart_accepts_the_run_request_on_entering_draft()
    {
        await using var host = await HostFixture.Start();
        var data = new JsonObject
        {
            ["system"] = "demo",
            ["masterRepo"] = _master,
            ["masterBranch"] = "main",
            ["changeDir"] = ChangeDir,
            ["repo"] = _product,
            ["branch"] = Branch,
            ["base"] = "main",
            ["request"] = "Make the greeter say goodbye too.",
        };
        var body = new JsonObject { ["id"] = "greeting", ["definitionId"] = "hoshin-light", ["data"] = data }.ToJsonString();
        using var created = await host.Client.PostAsync("/v1/entities", new StringContent(body, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal("applied", await host.Command("greeting", "start-greeting", "start", new JsonObject()));

        var entity = await host.WaitFor("greeting", e => e["data"]?["run"]?["key"] is not null, TimeSpan.FromSeconds(30));

        Assert.Equal("draft", entity["state"]!.GetValue<string>());
        var run = entity["data"]!["run"]!.Deserialize<RunRequest>(RunContract.Json)!;
        Assert.Equal(KataStep.Draft, run.Step);
        Assert.True(run.Interactive);
        Assert.Equal(_master, run.Repo);
        Assert.StartsWith("greeting-draft-0-0-", run.Key, StringComparison.Ordinal);
    }
}
