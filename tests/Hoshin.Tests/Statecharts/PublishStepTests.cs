using Hoshin.Tests.Unit;
using Hoshin.Workflow.Engine;
using Hoshin.Workflow.Git;
using Hoshin.Workflows.Activities;
using Hoshin.Workflows.Git;
using Hoshin.Workflows.Steps;
using Xunit;

namespace Hoshin.Tests.Statecharts;

/// <summary>Publish: the plan's own tests re-run on the branch tip, the branch pushed with credentials that reach only the push, one pull request, all of it idempotent.</summary>
public sealed class PublishStepTests : IDisposable
{
    private readonly TaskLoopFixture _fx = new();
    private readonly TestCommandRunner _tests = new();
    private readonly FakePullRequests _prs = new();
    private readonly PushRecorder _recorder = new(new ProcessCommandRunner());
    private readonly BranchPublisher _publisher;
    private readonly string _remote;

    public PublishStepTests()
    {
        _fx.CheckoutChangeBranch();
        _fx.CommitStep("T1", TaskCommits.Work);
        _remote = _fx.Product + ".remote.git";
        _publisher = Create(_fx, _tests, _prs, _recorder);
    }

    public void Dispose() => _fx.Dispose();

    private static BranchPublisher Create(TaskLoopFixture fx, IAllowListedCommandRunner tests, IPullRequestClient prs, ICommandRunner gitRunner)
    {
        var git = new ProcessGitClient(gitRunner);
        return new BranchPublisher(new Reconcile(fx.Git), fx.Git, TestServices.PlanReader, git, git, prs, tests);
    }

    private ActivityContext Context(TaskLoopFixture? fx = null) => (fx ?? _fx).Context("publish", 2);

    private string RemoteTip() =>
        TestGitFixture.Git(_remote, "rev-parse", "--verify", "--quiet", $"refs/heads/{TaskLoopFixture.Branch}^{{commit}}");

    private bool RemoteHasBranch() =>
        TestGitFixture.Git(_remote, "branch", "--list", TaskLoopFixture.Branch).Contains(TaskLoopFixture.Branch, StringComparison.Ordinal);

    private sealed class TestCommandRunner : IAllowListedCommandRunner
    {
        public List<string> Calls { get; } = [];

        public int ExitCode { get; set; }

        public string Output { get; set; } = "Passed!";

        public AllowListedCommandResult Run(string workingDirectory, IReadOnlyList<string> argv, TimeSpan? timeout = null, IReadOnlyDictionary<string, string>? extraEnv = null)
        {
            Calls.Add($"{workingDirectory}|{string.Join(' ', argv)}");
            return new AllowListedCommandResult(ExitCode, Output, false, TimeSpan.Zero);
        }
    }

    private sealed class FakePullRequests : IPullRequestClient
    {
        public List<OpenPullRequestInput> Opened { get; } = [];

        public string? SignIn { get; set; }

        public string? OpenError { get; set; }

        public string? HostOf(string remote) => "example.test";

        public string? SignInProblem(string cwd, string? host) => SignIn;

        public PullRequestRef? OpenPullRequest(string cwd, string branch) =>
            Opened.Count > 0 ? new PullRequestRef("https://example.test/pr/1", 1) : null;

        public OpenPullRequestResult OpenNew(string cwd, OpenPullRequestInput pr)
        {
            if (OpenError is not null)
            {
                return new OpenPullRequestResult(null, OpenError);
            }

            Opened.Add(pr);
            return new OpenPullRequestResult(new PullRequestRef("https://example.test/pr/1", 1), null);
        }

        public string? StateOf(string cwd, string url) => PullRequestStates.Open;
    }

    /// <summary>Runs every command for real and keeps the environment each push was given.</summary>
    private sealed class PushRecorder(ICommandRunner inner) : ICommandRunner
    {
        public List<IReadOnlyDictionary<string, string>> Pushes { get; } = [];

        public CommandOutcome Run(CommandRequest request)
        {
            Record(request);
            return inner.Run(request);
        }

        public Task<CommandOutcome> RunAsync(CommandRequest request, CancellationToken cancellationToken = default)
        {
            Record(request);
            return inner.RunAsync(request, cancellationToken);
        }

        private void Record(CommandRequest request)
        {
            if (request.Argv.Contains("push", StringComparer.Ordinal))
            {
                Pushes.Add(request.ExtraEnvironment ?? []);
            }
        }
    }

    [Fact]
    public void Drift_at_review_or_publish_raises_changedAfterAccept()
    {
        var ctx = Context();
        _fx.EditPlanByHand();

        var result = _publisher.Publish(ctx);

        Assert.Equal("draft.changedAfterAccept", result.Event);
        Assert.Empty(_tests.Calls);
        Assert.Empty(_recorder.Pushes);
        Assert.False(RemoteHasBranch());
        Assert.Empty(_prs.Opened);
    }

    [Fact]
    public void Checkout_on_another_branch_is_step_error()
    {
        TestGitFixture.Git(_fx.Product, "checkout", "-q", "main");

        var ex = Assert.Throws<InvalidOperationException>(() => _publisher.Publish(Context()));

        Assert.Contains("main", ex.Message, StringComparison.Ordinal);
        Assert.False(RemoteHasBranch());
    }

    [Fact]
    public void Publish_pushes_once_and_records_the_pr()
    {
        var first = _publisher.Publish(Context());
        var second = _publisher.Publish(Context());

        Assert.Equal("publish.succeeded", first.Event);
        Assert.Equal("https://example.test/pr/1", first.Payload!["prUrl"]!.GetValue<string>());
        Assert.Equal("publish.succeeded", second.Event);
        Assert.Equal("https://example.test/pr/1", second.Payload!["prUrl"]!.GetValue<string>());
        Assert.Equal(_fx.Git.Tip(_fx.Product, TaskLoopFixture.Branch), RemoteTip());
        Assert.Single(_recorder.Pushes);
        var pr = Assert.Single(_prs.Opened);
        Assert.Equal("main", pr.Base);
        Assert.Equal(TaskLoopFixture.Branch, pr.Head);
        Assert.Equal(2, _tests.Calls.Count);
        Assert.Equal($"{_fx.Product}|dotnet test tests/GreeterTests.cs", _tests.Calls[0]);
        Assert.Equal($"{_fx.Product}|dotnet test tests/FarewellTests.cs", _tests.Calls[1]);
    }

    [Fact]
    public void A_pushed_branch_without_a_pr_opens_one_without_pushing_again()
    {
        TestGitFixture.Git(_fx.Product, "push", "-q", "origin", TaskLoopFixture.Branch);

        var result = _publisher.Publish(Context());

        Assert.Equal("publish.succeeded", result.Event);
        Assert.Empty(_recorder.Pushes);
        Assert.Single(_prs.Opened);
    }

    [Fact]
    public void A_moved_branch_is_pushed_again()
    {
        _publisher.Publish(Context());
        _fx.CommitStep("T2", TaskCommits.Work);

        var result = _publisher.Publish(Context());

        Assert.Equal("publish.succeeded", result.Event);
        Assert.Equal(2, _recorder.Pushes.Count);
        Assert.Equal(_fx.Git.Tip(_fx.Product, TaskLoopFixture.Branch), RemoteTip());
    }

    [Fact]
    public void Failing_tests_at_publish_fail_it()
    {
        _tests.ExitCode = 1;
        _tests.Output = "Failed Demo.GreeterTests.Greets\nAssert.Equal() Failure";

        var result = _publisher.Publish(Context());

        Assert.Equal("publish.failed", result.Event);
        var error = result.Payload!["lastError"]!.GetValue<string>();
        Assert.Contains("dotnet test tests/GreeterTests.cs", error, StringComparison.Ordinal);
        Assert.Contains("Assert.Equal() Failure", error, StringComparison.Ordinal);
        Assert.Equal("publish", result.Payload["stuckFrom"]!.GetValue<string>());
        Assert.Empty(_recorder.Pushes);
        Assert.False(RemoteHasBranch());
        Assert.Empty(_prs.Opened);
    }

    [Fact]
    public void A_failed_pull_request_is_publish_failed()
    {
        _prs.OpenError = "gh: rate limited";

        var result = _publisher.Publish(Context());

        Assert.Equal("publish.failed", result.Event);
        Assert.Contains("gh: rate limited", result.Payload!["lastError"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_sign_in_problem_fails_before_anything_is_pushed()
    {
        _prs.SignIn = "gh is not signed in to example.test";

        var result = _publisher.Publish(Context());

        Assert.Equal("publish.failed", result.Event);
        Assert.Contains("not signed in", result.Payload!["lastError"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Empty(_recorder.Pushes);
    }

    [Fact]
    public void A_refused_push_is_publish_failed()
    {
        TestGitFixture.Git(_fx.Product, "remote", "set-url", "origin", Path.Combine(_fx.Product, "no-such-remote"));

        var result = _publisher.Publish(Context());

        Assert.Equal("publish.failed", result.Event);
        Assert.Contains("push", result.Payload!["lastError"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Empty(_prs.Opened);
    }

    [Fact]
    public void Push_credentials_reach_only_the_push()
    {
        var dump = OperatingSystem.IsWindows()
            ? "\"cmd\", \"/c\", \"set >> .git\\\\envdump.txt\""
            : "\"sh\", \"-c\", \"env >> .git/envdump.txt\"";
        using var fx = new TaskLoopFixture(plan => plan
            .Replace("\"test\": [\"dotnet\", \"test\", \"tests/GreeterTests.cs\"]", $"\"test\": [{dump}]", StringComparison.Ordinal)
            .Replace("\"test\": [\"dotnet\", \"test\", \"tests/FarewellTests.cs\"]", $"\"test\": [{dump}]", StringComparison.Ordinal));
        fx.CheckoutChangeBranch();
        fx.CommitStep("T1", TaskCommits.Work);
        var recorder = new PushRecorder(new ProcessCommandRunner());
        var publisher = Create(fx, new AllowListedCommandRunner(), _prs, recorder);
        string[] names = ["GH_TOKEN", "GITHUB_TOKEN", "GCM_HOSHIN_TEST_TOKEN"];
        var saved = names.ToDictionary(n => n, Environment.GetEnvironmentVariable);
        try
        {
            foreach (var name in names)
            {
                Environment.SetEnvironmentVariable(name, "s3cret-value");
            }

            var result = publisher.Publish(Context(fx));

            Assert.Equal("publish.succeeded", result.Event);
        }
        finally
        {
            foreach (var (name, value) in saved)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }

        var seen = File.ReadAllText(Path.Combine(fx.Product, ".git", "envdump.txt"));
        Assert.Contains("PATH", seen, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("s3cret-value", seen, StringComparison.Ordinal);
        foreach (var name in names)
        {
            Assert.DoesNotContain(name, seen, StringComparison.OrdinalIgnoreCase);
        }

        var push = Assert.Single(recorder.Pushes);
        Assert.Equal("s3cret-value", push["GCM_HOSHIN_TEST_TOKEN"]);
    }
}
