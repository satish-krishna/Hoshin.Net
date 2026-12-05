using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Hoshin.Tests.Unit;
using Hoshin.Workflow.Engine;
using Hoshin.Workflows.Activities;
using Hoshin.Workflows.Definitions;
using Hoshin.Workflows.Git;
using Hoshin.Workflows.Steps;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Hoshin.Tests.Statecharts;

/// <summary>
/// The judge after the implement run: no test file fixed at Red or owned by an earlier task changed, the task's tests pass, the work committed once
/// with the task's trailers.
/// </summary>
public sealed class JudgeGreenStepTests : IDisposable
{
    private const string Key = "greeting-scaffold-0-0-5";
    private const string Impl = "namespace Demo;\n\npublic class Greeter\n{\n    public string Greet(string name) { return \"hello \" + name; }\n\n    public string Existing() { return \"hi\"; }\n}\n";

    private readonly TaskLoopFixture _fx = new();
    private readonly RecordingRunner _runner = new();
    private readonly GreenJudge _judge;
    private readonly string _head;

    public JudgeGreenStepTests()
    {
        _judge = new GreenJudge(new Reconcile(_fx.Git), _fx.Git, TestServices.PlanReader, new TaskCommits(_fx.Client), _runner);
        _fx.CheckoutChangeBranch();
        CommitStep("src/Greeter.cs", TaskLoopFixture.StubSource, "T1", TaskCommits.Stubs);
        CommitStep("tests/GreeterTests.cs", "public class GreeterTests { }\n", "T1", TaskCommits.Test);
        _head = _fx.Git.Tip(_fx.Product, TaskLoopFixture.Branch)!;
    }

    public void Dispose() => _fx.Dispose();

    private sealed class RecordingRunner : IAllowListedCommandRunner
    {
        public List<string> Calls { get; } = [];

        public int ExitCode { get; set; }

        public string Output { get; set; } = "Passed!";

        public bool TimedOut { get; set; }

        public AllowListedCommandResult Run(string workingDirectory, IReadOnlyList<string> argv, TimeSpan? timeout = null, IReadOnlyDictionary<string, string>? extraEnv = null)
        {
            Calls.Add($"{workingDirectory}|{string.Join(' ', argv)}");
            return new AllowListedCommandResult(ExitCode, Output, TimedOut, TimeSpan.Zero);
        }
    }

    private void CommitStep(string path, string text, string taskId, string step)
    {
        TestGitFixture.Write(Path.Combine(_fx.Product, path), text);
        TestGitFixture.Git(_fx.Product, "add", "-A");
        TestGitFixture.Git(_fx.Product, "commit", "-q", "-m", $"step {taskId} {step}", "-m", $"Hoshin-Task: {taskId}\nHoshin-Step: {step}");
    }

    private static JsonObject KataData(bool asked = false) =>
        new() { ["kata"] = new JsonObject { ["key"] = Key, ["exitCode"] = 0, ["asked"] = asked } };

    private ActivityContext Context(int taskIndex = 0, int attempt = 0, bool asked = false, TaskLoopFixture? fx = null) =>
        (fx ?? _fx).Context("judgeGreen", taskIndex, attempt, _head, KataData(asked));

    private void Write(string path, string text) => TestGitFixture.Write(Path.Combine(_fx.Product, path), text);

    private int Commits() => int.Parse(TestGitFixture.Git(_fx.Product, "rev-list", "--count", "HEAD"), System.Globalization.CultureInfo.InvariantCulture);

    private static string[] ProblemsOf(ActivityResult r) => [.. r.Payload!["problems"]!.AsArray().Select(n => n!.GetValue<string>())];

    [Fact]
    public void Drift_raises_changedAfterAccept_and_commits_nothing()
    {
        Write("src/Greeter.cs", Impl);
        var ctx = Context();
        _fx.EditPlanByHand();
        var before = Commits();

        var result = _judge.Judge(ctx);

        Assert.Equal("draft.changedAfterAccept", result.Event);
        Assert.Equal(Key, result.Payload!["judgedKey"]!.GetValue<string>());
        Assert.Equal(before, Commits());
        Assert.Empty(_runner.Calls);
    }

    [Fact]
    public void Checkout_on_another_branch_is_step_error()
    {
        TestGitFixture.Git(_fx.Product, "checkout", "-q", "main");

        var ex = Assert.Throws<InvalidOperationException>(() => _judge.Judge(Context()));

        Assert.Contains("main", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Passing_work_is_committed_and_advances_the_task()
    {
        Write("src/Greeter.cs", Impl);

        var result = _judge.Judge(Context());

        Assert.Equal("task.passed", result.Event);
        Assert.Equal(1, result.Payload!["taskIndex"]!.GetValue<int>());
        Assert.Equal(0, result.Payload["attempt"]!.GetValue<int>());
        Assert.Equal(Key, result.Payload["judgedKey"]!.GetValue<string>());
        Assert.Equal("fix(T1): Greet", TestGitFixture.Git(_fx.Product, "log", "-1", "--format=%s"));
        var trailers = TestGitFixture.Git(_fx.Product, "log", "-1", "--format=%(trailers:key=Hoshin-Task,valueonly)%(trailers:key=Hoshin-Step,valueonly)");
        Assert.Contains("T1", trailers, StringComparison.Ordinal);
        Assert.Contains("work", trailers, StringComparison.Ordinal);
        Assert.Equal(["src/Greeter.cs"], TestGitFixture.Git(_fx.Product, "show", "--name-only", "--format=", "HEAD").Split('\n'));
        Assert.Equal($"{_fx.Product}|dotnet test tests/GreeterTests.cs", Assert.Single(_runner.Calls));
    }

    [Fact]
    public void Work_the_run_committed_itself_gets_a_marker_commit()
    {
        CommitStep("src/Greeter.cs", Impl, "T1", "own");
        var before = Commits();

        var result = _judge.Judge(Context());

        Assert.Equal("task.passed", result.Event);
        Assert.Equal(before + 1, Commits());
        Assert.Equal("fix(T1): Greet", TestGitFixture.Git(_fx.Product, "log", "-1", "--format=%s"));
        Assert.True(new TaskCommits(_fx.Client).Has(_fx.Product, TaskLoopFixture.Branch, "main", "T1", TaskCommits.Work));
    }

    [Fact]
    public void Test_file_edit_fails_the_task()
    {
        Write("src/Greeter.cs", Impl);
        Write("tests/GreeterTests.cs", "public class GreeterTests { /* weakened */ }\n");
        var before = Commits();

        var result = _judge.Judge(Context(attempt: 1));

        Assert.Equal("task.failed", result.Event);
        Assert.Equal(2, result.Payload!["attempt"]!.GetValue<int>());
        Assert.Contains(ProblemsOf(result), p => p.Contains("tests/GreeterTests.cs", StringComparison.Ordinal));
        Assert.Equal(Key, result.Payload["judgedKey"]!.GetValue<string>());
        Assert.Equal(before, Commits());
        Assert.Empty(_runner.Calls);
    }

    [Fact]
    public void Earlier_tasks_test_edit_fails_the_task()
    {
        CommitStep("src/Greeter.cs", Impl, "T1", TaskCommits.Work);
        CommitStep("tests/FarewellTests.cs", "public class FarewellTests { }\n", "T2", TaskCommits.Test);
        var head = _fx.Git.Tip(_fx.Product, TaskLoopFixture.Branch)!;
        Write("tests/GreeterTests.cs", "public class GreeterTests { /* weakened */ }\n");
        var before = Commits();

        var result = _judge.Judge(_fx.Context("judgeGreen", 1, 0, head, KataData()));

        Assert.Equal("task.failed", result.Event);
        Assert.Contains(ProblemsOf(result), p => p.Contains("tests/GreeterTests.cs", StringComparison.Ordinal));
        Assert.Equal(before, Commits());
        Assert.Empty(_runner.Calls);
    }

    [Fact]
    public void Failing_tests_count_an_attempt()
    {
        Write("src/Greeter.cs", Impl);
        _runner.ExitCode = 1;
        _runner.Output = "Failed Demo.GreeterTests.Greets\nAssert.Equal() Failure";
        var before = Commits();

        var result = _judge.Judge(Context(attempt: 1));

        Assert.Equal("task.failed", result.Event);
        Assert.Equal(2, result.Payload!["attempt"]!.GetValue<int>());
        Assert.Contains("Assert.Equal() Failure", result.Payload["lastError"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(Key, result.Payload["judgedKey"]!.GetValue<string>());
        Assert.Equal(before, Commits());
    }

    [Fact]
    public void Failing_output_is_bounded_and_a_timeout_is_named()
    {
        Write("src/Greeter.cs", Impl);
        _runner.ExitCode = 1;
        _runner.Output = new string('x', 3000);

        var failed = _judge.Judge(Context());

        Assert.True(failed.Payload!["lastError"]!.GetValue<string>().Length < 460, failed.Payload["lastError"]!.GetValue<string>());

        _runner.TimedOut = true;
        var timedOut = _judge.Judge(Context());

        Assert.Contains("timed out after 600s", timedOut.Payload!["lastError"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_test_file_only_an_earlier_tasks_command_names_is_locked()
    {
        using var fx = new TaskLoopFixture(plan => plan.Replace("\"test\": [\"dotnet\", \"test\", \"tests/GreeterTests.cs\"]", "\"test\": [\"dotnet\", \"test\", \"tests/GreeterTests.cs\", \"src/Greeter.spec.cs\"]", StringComparison.Ordinal));
        var judge = new GreenJudge(new Reconcile(fx.Git), fx.Git, TestServices.PlanReader, new TaskCommits(fx.Client), _runner);
        fx.CheckoutChangeBranch();
        Commit(fx, "src/Greeter.cs", TaskLoopFixture.StubSource, "T1", TaskCommits.Stubs);
        TestGitFixture.Write(Path.Combine(fx.Product, "src/Greeter.spec.cs"), "// shared spec\n");
        Commit(fx, "tests/GreeterTests.cs", "public class GreeterTests { }\n", "T1", TaskCommits.Test);
        Commit(fx, "src/Greeter.cs", Impl, "T1", TaskCommits.Work);
        Commit(fx, "tests/FarewellTests.cs", "public class FarewellTests { }\n", "T2", TaskCommits.Test);
        var head = fx.Git.Tip(fx.Product, TaskLoopFixture.Branch)!;
        TestGitFixture.Write(Path.Combine(fx.Product, "src/Greeter.spec.cs"), "// weakened\n");

        var result = judge.Judge(fx.Context("judgeGreen", 1, 0, head, KataData()));

        Assert.Equal("task.failed", result.Event);
        Assert.Contains(ProblemsOf(result), p => p.Contains("src/Greeter.spec.cs", StringComparison.Ordinal));
        Assert.Empty(_runner.Calls);
    }

    private static void Commit(TaskLoopFixture fx, string path, string text, string taskId, string step)
    {
        TestGitFixture.Write(Path.Combine(fx.Product, path), text);
        TestGitFixture.Git(fx.Product, "add", "-A");
        TestGitFixture.Git(fx.Product, "commit", "-q", "-m", $"step {taskId} {step}", "-m", $"Hoshin-Task: {taskId}\nHoshin-Step: {step}");
    }

    [Fact]
    public void Asking_in_a_non_interactive_step_blocks_the_task()
    {
        Write("src/Greeter.cs", Impl);

        var result = _judge.Judge(Context(asked: true));

        Assert.Equal("task.blocked", result.Event);
        Assert.Equal(Key, result.Payload!["judgedKey"]!.GetValue<string>());
        Assert.Empty(_runner.Calls);
    }

    [Fact]
    public void Green_is_committed_once()
    {
        Write("src/Greeter.cs", Impl);

        var first = _judge.Judge(Context());
        var afterFirst = Commits();
        var second = _judge.Judge(Context());

        Assert.Equal("task.passed", first.Event);
        Assert.Equal("task.passed", second.Event);
        Assert.Equal(1, second.Payload!["taskIndex"]!.GetValue<int>());
        Assert.Equal(0, second.Payload["attempt"]!.GetValue<int>());
        Assert.Equal(Key, second.Payload["judgedKey"]!.GetValue<string>());
        Assert.Equal(afterFirst, Commits());
        Assert.Single(_runner.Calls);
    }

    private JsonObject WalkData(int taskIndex, int attempt, string head, int exitCode)
    {
        _runner.ExitCode = exitCode;
        var data = _fx.Context("judgeGreen", taskIndex, attempt, head, KataData()).Data;
        data["taskCount"] = 2;
        data["maxAttempts"] = 3;
        data["run"] = new JsonObject { ["key"] = Key, ["head"] = head };
        return data;
    }

    /// <summary>Runs the real judge-green activity and the real judgeGreen transitions on a host; the states they lead to are stubs.</summary>
    private async Task<JsonObject> Walk(JsonObject data)
    {
        await using var host = await HostFixture.Start(extra: b => b.Services.AddSingleton<IAllowListedCommandRunner>(_runner));
        var source = JsonNode.Parse(TrackDefinitions.All.Single(d => d.EntityType == "hoshin-light").Json)!;
        var states = new JsonObject
        {
            ["created"] = new JsonObject { ["on"] = new JsonObject { ["start"] = new JsonArray(new JsonObject { ["to"] = "judgeGreen" }) } },
            ["judgeGreen"] = source["states"]!["judgeGreen"]!.DeepClone(),
        };
        foreach (var target in new[] { "taskStart", "review", "implement", "buildStuck", "draftDecision" })
        {
            states[target] = new JsonObject();
        }

        var chart = new JsonObject
        {
            ["entityType"] = "probe-green",
            ["version"] = 1,
            ["dataSchema"] = source["dataSchema"]!.DeepClone(),
            ["initial"] = "created",
            ["states"] = states,
        };
        await host.PublishDefinition(chart.ToJsonString());
        var body = new JsonObject { ["id"] = "greeting", ["definitionId"] = "probe-green", ["data"] = data }.ToJsonString();
        using var created = await host.Client.PostAsync("/v1/entities", new StringContent(body, Encoding.UTF8, "application/json"));
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        Assert.Equal("applied", await host.Command("greeting", "start-greeting", "start", new JsonObject()));
        return await host.WaitFor("greeting", e => e["state"]!.GetValue<string>() is not ("judgeGreen" or "created"), TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task Last_task_passing_routes_to_review()
    {
        CommitStep("src/Greeter.cs", Impl, "T1", TaskCommits.Work);
        CommitStep("tests/FarewellTests.cs", "public class FarewellTests { }\n", "T2", TaskCommits.Test);
        var head = _fx.Git.Tip(_fx.Product, TaskLoopFixture.Branch)!;
        Write("src/Greeter.cs", Impl + "// farewell\n");
        var entity = await Walk(WalkData(1, 0, head, 0));

        Assert.Equal("review", entity["state"]!.GetValue<string>());
        Assert.Equal(2, entity["data"]!["taskIndex"]!.GetValue<int>());
        Assert.Equal(Key, entity["data"]!["judgedKey"]!.GetValue<string>());
    }

    [Fact]
    public async Task Exhausted_attempts_route_to_buildStuck()
    {
        Write("src/Greeter.cs", Impl);

        var entity = await Walk(WalkData(0, 2, _head, 1));

        Assert.Equal("buildStuck", entity["state"]!.GetValue<string>());
        Assert.Equal(3, entity["data"]!["attempt"]!.GetValue<int>());
    }
}
