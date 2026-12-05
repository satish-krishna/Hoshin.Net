using System.Text.Json.Nodes;
using Hoshin.Tests.Unit;
using Hoshin.Workflow.Changes;
using Hoshin.Workflow.Common;
using Hoshin.Workflow.Engine;
using Hoshin.Workflow.Git;
using Hoshin.Workflow.Workspace;
using Hoshin.Workflows.Activities;
using Hoshin.Workflows.Git;
using Hoshin.Workflows.Steps;
using Xunit;

namespace Hoshin.Tests.Statecharts;

/// <summary>
/// Publish: the plan's own tests re-run on a clean branch tip, the product branch and the master branch pushed with credentials that reach only the push,
/// one pull request each, all of it idempotent.
/// </summary>
[Collection("process-environment")]
public sealed class PublishStepTests : IDisposable
{
    private const string MasterBranch = "docs/greeting";

    private readonly TaskLoopFixture _fx = new();
    private readonly TestCommandRunner _tests = new();
    private readonly FakePullRequests _prs = new();
    private readonly PushRecorder _recorder = new(new ProcessCommandRunner());
    private readonly BranchPublisher _publisher;

    public PublishStepTests()
    {
        PrepareMaster(_fx);
        _fx.CheckoutChangeBranch();
        _fx.CommitStep("T1", TaskCommits.Work);
        _publisher = Create(_fx, _tests, _prs, _recorder);
    }

    public void Dispose() => _fx.Dispose();

    /// <summary>Puts the master checkout on its own branch, one commit ahead of <c>main</c> (the review the judge committed), as it is when publish runs.</summary>
    private static void PrepareMaster(TaskLoopFixture fx)
    {
        TestGitFixture.Git(fx.Master, "checkout", "-q", "-b", MasterBranch);
        TestGitFixture.Commit(fx.Master, new() { [$"{TaskLoopFixture.ChangeDir}/build/review.md"] = "# review\n" }, "docs(greeting): review 1");
    }

    private static BranchPublisher Create(TaskLoopFixture fx, IAllowListedCommandRunner tests, IPullRequestClient prs, ICommandRunner gitRunner)
    {
        var git = new ProcessGitClient(gitRunner);
        var files = new PhysicalFileSystem();
        var scopes = new ScopeRules(new ChangeRecordStore(files), new MarkerReader(files), files);
        return new BranchPublisher(new Reconcile(fx.Git), fx.Git, TestServices.PlanReader, git, git, git, git, git, prs, tests, scopes);
    }

    private static ActivityContext Context(TaskLoopFixture fx) =>
        fx.Context("publish", 2, extra: new JsonObject { ["masterBranch"] = MasterBranch });

    private ActivityContext Context() => Context(_fx);

    private static string RemoteTip(string repo, string branch) =>
        TestGitFixture.Git(repo + ".remote.git", "rev-parse", "--verify", "--quiet", $"refs/heads/{branch}^{{commit}}");

    private static bool RemoteHas(string repo, string branch) =>
        TestGitFixture.Git(repo + ".remote.git", "branch", "--list", branch).Contains(branch, StringComparison.Ordinal);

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
        private readonly Dictionary<string, PullRequestRef> _open = [];

        public List<(string Repo, OpenPullRequestInput Input)> Opened { get; } = [];

        public string? SignIn { get; set; }

        public string? OpenError { get; set; }

        public string? HostOf(string remote) => "example.test";

        public string? SignInProblem(string cwd, string? host) => SignIn;

        public PullRequestRef? OpenPullRequest(string cwd, string branch) => _open.GetValueOrDefault($"{cwd}|{branch}");

        public OpenPullRequestResult OpenNew(string cwd, OpenPullRequestInput pr)
        {
            if (OpenError is not null)
            {
                return new OpenPullRequestResult(null, OpenError);
            }

            Opened.Add((cwd, pr));
            var made = new PullRequestRef($"https://example.test/pr/{Opened.Count}", Opened.Count);
            _open[$"{cwd}|{pr.Head}"] = made;
            return new OpenPullRequestResult(made, null);
        }

        public string? StateOf(string cwd, string url) => PullRequestStates.Open;
    }

    /// <summary>Runs every command for real and keeps the directory and environment of each push.</summary>
    private sealed class PushRecorder(ICommandRunner inner) : ICommandRunner
    {
        public List<(string Dir, IReadOnlyDictionary<string, string> Env)> Pushes { get; } = [];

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
                Pushes.Add((request.WorkingDirectory, request.ExtraEnvironment ?? []));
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
        Assert.False(RemoteHas(_fx.Product, TaskLoopFixture.Branch));
        Assert.Empty(_prs.Opened);
    }

    [Fact]
    public void Checkout_on_another_branch_is_step_error()
    {
        TestGitFixture.Git(_fx.Product, "checkout", "-q", "main");

        var ex = Assert.Throws<InvalidOperationException>(() => _publisher.Publish(Context()));

        Assert.Contains("main", ex.Message, StringComparison.Ordinal);
        Assert.False(RemoteHas(_fx.Product, TaskLoopFixture.Branch));
    }

    [Theory]
    [InlineData("untracked")]
    [InlineData("modified")]
    public void A_dirty_checkout_is_step_error_with_nothing_pushed(string kind)
    {
        TestGitFixture.Write(Path.Combine(_fx.Product, kind == "untracked" ? "src/New.cs" : "src/Greeter.cs"), "// not committed\n");

        var ex = Assert.Throws<InvalidOperationException>(() => _publisher.Publish(Context()));

        Assert.Contains("uncommitted", ex.Message, StringComparison.Ordinal);
        Assert.Empty(_tests.Calls);
        Assert.Empty(_recorder.Pushes);
        Assert.Empty(_prs.Opened);
    }

    [Fact]
    public void Publish_pushes_both_branches_once_and_records_both_prs()
    {
        var first = _publisher.Publish(Context());
        var second = _publisher.Publish(Context());

        Assert.Equal("publish.succeeded", first.Event);
        Assert.Equal("https://example.test/pr/1", first.Payload!["prUrl"]!.GetValue<string>());
        Assert.Equal("https://example.test/pr/2", first.Payload["masterPrUrl"]!.GetValue<string>());
        Assert.Equal("publish.succeeded", second.Event);
        Assert.Equal("https://example.test/pr/1", second.Payload!["prUrl"]!.GetValue<string>());
        Assert.Equal("https://example.test/pr/2", second.Payload["masterPrUrl"]!.GetValue<string>());
        Assert.Equal(_fx.Git.Tip(_fx.Product, TaskLoopFixture.Branch), RemoteTip(_fx.Product, TaskLoopFixture.Branch));
        Assert.Equal(_fx.Git.Tip(_fx.Master, MasterBranch), RemoteTip(_fx.Master, MasterBranch));
        Assert.Equal([_fx.Product, _fx.Master], _recorder.Pushes.Select(p => p.Dir));
        Assert.Equal(2, _prs.Opened.Count);
        var (productRepo, product) = _prs.Opened[0];
        Assert.Equal(_fx.Product, productRepo);
        Assert.Equal(("main", TaskLoopFixture.Branch, "greeting"), (product.Base, product.Head, product.Title));
        var (masterRepo, master) = _prs.Opened[1];
        Assert.Equal(_fx.Master, masterRepo);
        Assert.Equal(("main", MasterBranch), (master.Base, master.Head));
        Assert.Contains("https://example.test/pr/1", master.Body, StringComparison.Ordinal);
        Assert.Equal(2, _tests.Calls.Count);
        Assert.Equal($"{_fx.Product}|dotnet test tests/GreeterTests.cs", _tests.Calls[0]);
        Assert.Equal($"{_fx.Product}|dotnet test tests/FarewellTests.cs", _tests.Calls[1]);
    }

    [Fact]
    public void A_published_change_stays_published_when_a_test_run_left_untracked_output()
    {
        var first = _publisher.Publish(Context());
        TestGitFixture.Write(Path.Combine(_fx.Product, "TestResults", "run.trx"), "output of a test run\n");

        var again = _publisher.Publish(Context());

        Assert.Equal("publish.succeeded", again.Event);
        Assert.Equal(first.Payload!["prUrl"]!.GetValue<string>(), again.Payload!["prUrl"]!.GetValue<string>());
        Assert.Equal(2, _tests.Calls.Count);
        Assert.Equal(2, _recorder.Pushes.Count);
        Assert.Equal(2, _prs.Opened.Count);
    }

    [Fact]
    public void A_pushed_branch_without_a_pr_opens_one_without_pushing_again()
    {
        TestGitFixture.Git(_fx.Product, "push", "-q", "origin", TaskLoopFixture.Branch);
        TestGitFixture.Git(_fx.Master, "push", "-q", "origin", MasterBranch);

        var result = _publisher.Publish(Context());

        Assert.Equal("publish.succeeded", result.Event);
        Assert.Empty(_recorder.Pushes);
        Assert.Equal(2, _prs.Opened.Count);
        Assert.Equal(2, _tests.Calls.Count);
    }

    [Fact]
    public void A_moved_product_branch_is_pushed_again_and_the_master_branch_is_not()
    {
        _publisher.Publish(Context());
        _fx.CommitStep("T2", TaskCommits.Work);

        var result = _publisher.Publish(Context());

        Assert.Equal("publish.succeeded", result.Event);
        Assert.Equal([_fx.Product, _fx.Master, _fx.Product], _recorder.Pushes.Select(p => p.Dir));
        Assert.Equal(_fx.Git.Tip(_fx.Product, TaskLoopFixture.Branch), RemoteTip(_fx.Product, TaskLoopFixture.Branch));
        Assert.Equal(4, _tests.Calls.Count);
    }

    [Fact]
    public void Failing_tests_at_publish_fail_it_with_nothing_pushed()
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
        Assert.False(RemoteHas(_fx.Product, TaskLoopFixture.Branch));
        Assert.False(RemoteHas(_fx.Master, MasterBranch));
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
    public void A_remote_that_cannot_be_reached_fails_before_anything_is_pushed()
    {
        TestGitFixture.Git(_fx.Product, "remote", "set-url", "origin", Path.Combine(_fx.Product, "no-such-remote"));

        var result = _publisher.Publish(Context());

        Assert.Equal("publish.failed", result.Event);
        Assert.Contains("cannot be reached", result.Payload!["lastError"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Empty(_recorder.Pushes);
        Assert.Empty(_prs.Opened);
    }

    [Fact]
    public void A_remote_master_branch_holding_other_work_fails_before_either_repository_is_pushed()
    {
        TestGitFixture.Git(_fx.Master, "push", "-q", "origin", MasterBranch);
        TestGitFixture.Git(_fx.Master, "reset", "-q", "--hard", "HEAD~1");
        TestGitFixture.Commit(_fx.Master, new() { ["other.txt"] = "different history\n" }, "docs(greeting): other");

        var result = _publisher.Publish(Context());

        Assert.Equal("publish.failed", result.Event);
        Assert.Contains("already taken", result.Payload!["lastError"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Empty(_recorder.Pushes);
        Assert.False(RemoteHas(_fx.Product, TaskLoopFixture.Branch));
        Assert.Empty(_prs.Opened);
    }

    [Fact]
    public void A_refused_push_is_publish_failed()
    {
        var hook = Path.Combine(_fx.Product, ".git", "hooks", "pre-push");
        TestGitFixture.Write(hook, "#!/bin/sh\necho refused by hook >&2\nexit 1\n");

        var result = _publisher.Publish(Context());

        Assert.Equal("publish.failed", result.Event);
        Assert.Contains("pushing", result.Payload!["lastError"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Empty(_prs.Opened);
    }

    [Fact]
    public void The_title_comes_from_the_naming_template_the_base_branch_declares()
    {
        TestGitFixture.Git(_fx.Master, "checkout", "-q", "main");
        TestGitFixture.Commit(
            _fx.Master,
            new() { [".hoshin.json"] = """{"version":1,"layout":"workspace","hooks":{},"gateRetries":3,"systems":{"demo":{"repos":["app"],"naming":{"branch":"{type}/{slug}","pullRequestTitle":"{type}({scope}): {title}"}}}}""" },
            "chore: marker");
        TestGitFixture.Git(_fx.Master, "checkout", "-q", MasterBranch);
        TestGitFixture.Git(_fx.Master, "merge", "-q", "--no-edit", "main");

        var result = _publisher.Publish(Context());

        Assert.Equal("publish.succeeded", result.Event);
        Assert.Equal("fix(demo): greeting", _prs.Opened[0].Input.Title);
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
        PrepareMaster(fx);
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

        Assert.Equal(2, recorder.Pushes.Count);
        Assert.All(recorder.Pushes, push => Assert.Equal("s3cret-value", push.Env["GCM_HOSHIN_TEST_TOKEN"]));
    }
}
