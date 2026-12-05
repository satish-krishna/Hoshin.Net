using System.Text.Json.Nodes;
using Hoshin.Tests.Unit;
using Hoshin.Workflow.Engine;
using Hoshin.Workflows.Activities;
using Hoshin.Workflows.Git;
using Hoshin.Workflows.Steps;
using Xunit;

namespace Hoshin.Tests.Statecharts;

/// <summary>The judge after the write-tests run: only test files changed, the task's tests fail for the right reason, committed once with the task's trailers.</summary>
public sealed class JudgeRedStepTests : IDisposable
{
    private const string Key = "greeting-scaffold-0-0-5";

    private readonly TaskLoopFixture _fx = new();
    private readonly RecordingRunner _runner = new();
    private readonly RedJudge _judge;
    private readonly string _head;

    public JudgeRedStepTests()
    {
        _judge = new RedJudge(new Reconcile(_fx.Git), _fx.Git, TestServices.PlanReader, new TaskCommits(_fx.Client), _runner);
        _head = _fx.CheckoutChangeBranch();
    }

    public void Dispose() => _fx.Dispose();

    private sealed class RecordingRunner : IAllowListedCommandRunner
    {
        public List<string> Calls { get; } = [];

        public int ExitCode { get; set; } = 1;

        public string Output { get; set; } = "Failed Demo.GreeterTests.Greets [1 ms]\nAssert.Equal() Failure";

        public AllowListedCommandResult Run(string workingDirectory, IReadOnlyList<string> argv, TimeSpan? timeout = null, IReadOnlyDictionary<string, string>? extraEnv = null)
        {
            Calls.Add($"{workingDirectory}|{string.Join(' ', argv)}");
            return new AllowListedCommandResult(ExitCode, Output, false, TimeSpan.Zero);
        }
    }

    private ActivityContext Context(bool asked = false) =>
        _fx.Context("judgeRed", runHead: _head, extra: new JsonObject { ["kata"] = new JsonObject { ["key"] = Key, ["exitCode"] = 0, ["asked"] = asked } });

    private void Write(string path, string text) => TestGitFixture.Write(Path.Combine(_fx.Product, path), text);

    private int Commits() => int.Parse(TestGitFixture.Git(_fx.Product, "rev-list", "--count", "HEAD"), System.Globalization.CultureInfo.InvariantCulture);

    private static string[] ProblemsOf(ActivityResult r) => [.. r.Payload!["problems"]!.AsArray().Select(n => n!.GetValue<string>())];

    [Fact]
    public void Drift_raises_changedAfterAccept_and_commits_nothing()
    {
        Write("tests/GreeterTests.cs", "public class GreeterTests { }\n");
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
        Write("tests/GreeterTests.cs", "public class GreeterTests { }\n");

        var ex = Assert.Throws<InvalidOperationException>(() => _judge.Judge(Context()));

        Assert.Contains("main", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Failing_tests_are_Red_and_committed()
    {
        Write("tests/GreeterTests.cs", "public class GreeterTests { }\n");

        var result = _judge.Judge(Context());

        Assert.Equal("red.observed", result.Event);
        Assert.Equal(Key, result.Payload!["judgedKey"]!.GetValue<string>());
        Assert.Equal("test(T1): add failing tests", TestGitFixture.Git(_fx.Product, "log", "-1", "--format=%s"));
        var trailers = TestGitFixture.Git(_fx.Product, "log", "-1", "--format=%(trailers:key=Hoshin-Task,valueonly)%(trailers:key=Hoshin-Step,valueonly)");
        Assert.Contains("T1", trailers, StringComparison.Ordinal);
        Assert.Contains("test", trailers, StringComparison.Ordinal);
        Assert.Equal(["tests/GreeterTests.cs"], TestGitFixture.Git(_fx.Product, "show", "--name-only", "--format=", "HEAD").Split('\n'));
        var call = Assert.Single(_runner.Calls);
        Assert.Equal($"{_fx.Product}|dotnet test tests/GreeterTests.cs", call);
    }

    [Fact]
    public void Compile_error_is_not_Red()
    {
        Write("tests/GreeterTests.cs", "public class GreeterTests { ");
        _runner.Output = "tests/GreeterTests.cs(1,30): error CS1513: } expected";
        var before = Commits();

        var result = _judge.Judge(Context());

        Assert.Equal("red.failed", result.Event);
        Assert.Contains(ProblemsOf(result), p => p.Contains("CS1513", StringComparison.Ordinal));
        Assert.Equal(Key, result.Payload!["judgedKey"]!.GetValue<string>());
        Assert.Equal(before, Commits());
    }

    [Fact]
    public void A_long_failure_is_cut_to_a_bounded_problem()
    {
        Write("tests/GreeterTests.cs", "public class GreeterTests { ");
        _runner.Output = "tests/GreeterTests.cs(1,30): error CS1513: } expected " + new string('x', 3000);

        var result = _judge.Judge(Context());

        Assert.Equal("red.failed", result.Event);
        Assert.All(ProblemsOf(result), p => Assert.True(p.Length < 600, p.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Contains(ProblemsOf(result), p => p.Contains("CS1513", StringComparison.Ordinal));
    }

    [Fact]
    public void Missing_symbol_compile_error_is_not_Red()
    {
        Write("tests/GreeterTests.cs", "public class GreeterTests { }\n");
        _runner.Output = "tests/GreeterTests.cs(9,20): error CS1061: 'Greeter' does not contain a definition for 'Shout'";
        var before = Commits();

        var result = _judge.Judge(Context());

        Assert.Equal("red.failed", result.Event);
        Assert.Contains(ProblemsOf(result), p => p.Contains("CS1061", StringComparison.Ordinal));
        Assert.Equal(before, Commits());
    }

    [Fact]
    public void A_shared_test_helper_is_still_Red()
    {
        Write("tests/GreeterTests.cs", "public class GreeterTests { }\n");
        Write("tests/Helpers.cs", "public static class Helpers { }\n");

        var result = _judge.Judge(Context());

        Assert.Equal("red.observed", result.Event);
        Assert.Equal(["tests/GreeterTests.cs", "tests/Helpers.cs"], TestGitFixture.Git(_fx.Product, "show", "--name-only", "--format=", "HEAD").Split('\n'));
    }

    [Fact]
    public void Passing_tests_are_not_Red()
    {
        Write("tests/GreeterTests.cs", "public class GreeterTests { }\n");
        _runner.ExitCode = 0;
        _runner.Output = "Passed!";
        var before = Commits();

        var result = _judge.Judge(Context());

        Assert.Equal("red.failed", result.Event);
        Assert.Contains(ProblemsOf(result), p => p.Contains("passed", StringComparison.Ordinal));
        Assert.Equal(before, Commits());
    }

    [Fact]
    public void Production_edit_in_test_step_fails()
    {
        Write("tests/GreeterTests.cs", "public class GreeterTests { }\n");
        Write("src/Greeter.cs", TaskLoopFixture.StubSource);
        var before = Commits();

        var result = _judge.Judge(Context());

        Assert.Equal("red.failed", result.Event);
        Assert.Contains(ProblemsOf(result), p => p.Contains("src/Greeter.cs", StringComparison.Ordinal));
        Assert.Equal(Key, result.Payload!["judgedKey"]!.GetValue<string>());
        Assert.Equal(before, Commits());
        Assert.Empty(_runner.Calls);
    }

    [Fact]
    public void Asking_in_a_non_interactive_step_blocks_the_task()
    {
        Write("tests/GreeterTests.cs", "public class GreeterTests { }\n");
        var before = Commits();

        var result = _judge.Judge(Context(asked: true));

        Assert.Equal("task.blocked", result.Event);
        Assert.Equal(Key, result.Payload!["judgedKey"]!.GetValue<string>());
        Assert.Equal(before, Commits());
        Assert.Empty(_runner.Calls);
    }

    [Fact]
    public void Red_is_committed_once()
    {
        Write("tests/GreeterTests.cs", "public class GreeterTests { }\n");

        var first = _judge.Judge(Context());
        var afterFirst = Commits();
        var second = _judge.Judge(Context());

        Assert.Equal("red.observed", first.Event);
        Assert.Equal("red.observed", second.Event);
        Assert.Equal(Key, second.Payload!["judgedKey"]!.GetValue<string>());
        Assert.Equal(afterFirst, Commits());
        Assert.Single(_runner.Calls);
    }
}
