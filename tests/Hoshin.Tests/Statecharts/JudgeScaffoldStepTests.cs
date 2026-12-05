using Hoshin.Tests.Unit;
using Hoshin.Workflow.Engine;
using Hoshin.Workflows.Activities;
using Hoshin.Workflows.Git;
using Hoshin.Workflows.Steps;
using Xunit;

namespace Hoshin.Tests.Statecharts;

/// <summary>The judge after the scaffold run: only production stubs that only throw, that compile, committed once with the task's trailers.</summary>
public sealed class JudgeScaffoldStepTests : IDisposable
{
    private readonly TaskLoopFixture _fx = new();
    private readonly RecordingRunner _runner = new();
    private readonly ScaffoldJudge _judge;
    private readonly string _head;

    public JudgeScaffoldStepTests()
    {
        _judge = new ScaffoldJudge(new Reconcile(_fx.Git), _fx.Git, TestServices.PlanReader, new TaskCommits(_fx.Client), _runner);
        _head = _fx.CheckoutChangeBranch();
    }

    public void Dispose() => _fx.Dispose();

    private sealed class RecordingRunner : IAllowListedCommandRunner
    {
        public List<string> Calls { get; } = [];

        public int ExitCode { get; set; }

        public AllowListedCommandResult Run(string workingDirectory, IReadOnlyList<string> argv, TimeSpan? timeout = null, IReadOnlyDictionary<string, string>? extraEnv = null)
        {
            Calls.Add(string.Join(' ', argv));
            return new AllowListedCommandResult(ExitCode, ExitCode == 0 ? "" : "error CS1002: ; expected", false, TimeSpan.Zero);
        }
    }

    private ActivityContext Context() => _fx.Context("judgeScaffold", runHead: _head);

    private void WriteProduct(string path, string text) => TestGitFixture.Write(Path.Combine(_fx.Product, path), text);

    private int Commits() => int.Parse(TestGitFixture.Git(_fx.Product, "rev-list", "--count", "HEAD"), System.Globalization.CultureInfo.InvariantCulture);

    private static string[] ProblemsOf(ActivityResult r) => [.. r.Payload!["problems"]!.AsArray().Select(n => n!.GetValue<string>())];

    [Fact]
    public void Scaffold_touching_a_test_file_fails()
    {
        WriteProduct("src/Greeter.cs", TaskLoopFixture.StubSource);
        WriteProduct("tests/GreeterTests.cs", "public class GreeterTests { }\n");
        var before = Commits();

        var result = _judge.Judge(Context());

        Assert.Equal("scaffold.failed", result.Event);
        Assert.Contains(ProblemsOf(result), p => p.Contains("tests/GreeterTests.cs", StringComparison.Ordinal));
        Assert.Equal("greeting-scaffold-0-0-5", result.Payload!["judgedKey"]!.GetValue<string>());
        Assert.Equal(before, Commits());
        Assert.Empty(_runner.Calls);
    }

    [Fact]
    public void Scaffold_with_logic_in_a_body_fails()
    {
        WriteProduct("src/Greeter.cs", TaskLoopFixture.StubSource.Replace("throw new System.NotImplementedException();", "return \"Hello \" + name;", StringComparison.Ordinal));
        var before = Commits();

        var result = _judge.Judge(Context());

        Assert.Equal("scaffold.failed", result.Event);
        Assert.Contains(ProblemsOf(result), p => p.Contains("src/Greeter.cs:6", StringComparison.Ordinal) && p.Contains("more than throw", StringComparison.Ordinal));
        Assert.Equal(before, Commits());
        Assert.Empty(_runner.Calls);
    }

    [Fact]
    public void Scaffold_is_committed_once()
    {
        WriteProduct("src/Greeter.cs", TaskLoopFixture.StubSource);

        var first = _judge.Judge(Context());
        var afterFirst = Commits();
        var second = _judge.Judge(Context());

        Assert.Equal("scaffold.passed", first.Event);
        Assert.Equal("scaffold.passed", second.Event);
        Assert.Equal("greeting-scaffold-0-0-5", first.Payload!["judgedKey"]!.GetValue<string>());
        Assert.Equal(afterFirst, Commits());
        Assert.Single(_runner.Calls);
        Assert.Equal("chore(T1): add stubs", TestGitFixture.Git(_fx.Product, "log", "-1", "--format=%s"));
        var trailers = TestGitFixture.Git(_fx.Product, "log", "-1", "--format=%(trailers:key=Hoshin-Task,valueonly)%(trailers:key=Hoshin-Step,valueonly)");
        Assert.Contains("T1", trailers, StringComparison.Ordinal);
        Assert.Contains("stubs", trailers, StringComparison.Ordinal);
        Assert.Equal(["src/Greeter.cs"], TestGitFixture.Git(_fx.Product, "show", "--name-only", "--format=", "HEAD").Split('\n'));
    }

    [Fact]
    public void Drift_at_judge_scaffold_raises_changedAfterAccept()
    {
        WriteProduct("src/Greeter.cs", TaskLoopFixture.StubSource);
        var ctx = Context();
        _fx.EditPlanByHand();
        var before = Commits();

        var result = _judge.Judge(ctx);

        Assert.Equal("draft.changedAfterAccept", result.Event);
        Assert.Equal("greeting-scaffold-0-0-5", result.Payload!["judgedKey"]!.GetValue<string>());
        Assert.Equal(before, Commits());
        Assert.Empty(_runner.Calls);
    }

    [Fact]
    public void A_task_in_another_language_fails_with_the_csharp_only_message()
    {
        using var fx = new TaskLoopFixture(plan => plan.Replace("src/Greeter.cs", "src/greeter.py", StringComparison.Ordinal));
        var head = fx.CheckoutChangeBranch();
        TestGitFixture.Write(Path.Combine(fx.Product, "src/greeter.py"), "def greet(name):\n    raise NotImplementedError\n");
        var judge = new ScaffoldJudge(new Reconcile(fx.Git), fx.Git, TestServices.PlanReader, new TaskCommits(fx.Client), _runner);

        var result = judge.Judge(fx.Context("judgeScaffold", runHead: head));

        Assert.Equal("scaffold.failed", result.Event);
        Assert.Equal([ScaffoldJudge.CSharpOnly], ProblemsOf(result));
        Assert.Empty(_runner.Calls);
    }

    [Fact]
    public void A_compile_failure_fails_the_scaffold()
    {
        WriteProduct("src/Greeter.cs", TaskLoopFixture.StubSource);
        _runner.ExitCode = 1;
        var before = Commits();

        var result = _judge.Judge(Context());

        Assert.Equal("scaffold.failed", result.Event);
        Assert.Contains(ProblemsOf(result), p => p.Contains("CS1002", StringComparison.Ordinal));
        Assert.Equal(before, Commits());
    }

    [Fact]
    public void A_scaffold_that_changed_nothing_fails()
    {
        var result = _judge.Judge(Context());

        Assert.Equal("scaffold.failed", result.Event);
        Assert.Contains(ProblemsOf(result), p => p.Contains("changed nothing", StringComparison.Ordinal));
    }

    [Fact]
    public void A_checkout_on_another_branch_is_an_error()
    {
        TestGitFixture.Git(_fx.Product, "checkout", "-q", "main");
        WriteProduct("src/Greeter.cs", TaskLoopFixture.StubSource);

        var ex = Assert.Throws<InvalidOperationException>(() => _judge.Judge(Context()));

        Assert.Contains("main", ex.Message, StringComparison.Ordinal);
    }
}
