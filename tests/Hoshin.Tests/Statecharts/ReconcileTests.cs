using System.Text.Json.Nodes;
using Hoshin.Tests.Unit;
using Hoshin.Workflow.Git;
using Hoshin.Workflows.Activities;
using Hoshin.Workflows.Git;
using Xunit;

namespace Hoshin.Tests.Statecharts;

/// <summary>"Git wins": the accepted documents' blob ids are compared with git by ref, on real temporary repositories.</summary>
public sealed class ReconcileTests : IDisposable
{
    private const string ChangeDir = "intent/demo/greeting";
    private static readonly string[] Docs = ["intent", "spec", "plan"];

    private readonly TempDir _tmp = new("hoshin-reconcile-");
    private readonly ProcessGitClient _client = new(new ProcessCommandRunner());
    private readonly ChangeGit _git;
    private readonly Reconcile _reconcile;
    private readonly string _master;

    public ReconcileTests()
    {
        _git = new ChangeGit(_client, _client, _client, _client);
        _reconcile = new Reconcile(_git);
        _master = TestGitFixture.InitRepo(
            Path.Combine(_tmp.Path, "master"),
            Docs.ToDictionary(d => $"{ChangeDir}/{d}.md", d => $"# {d}\n"));
    }

    public void Dispose() => _tmp.Dispose();

    private ActivityContext Context(bool accepted = true)
    {
        var data = new JsonObject { ["masterRepo"] = _master, ["masterBranch"] = "main", ["changeDir"] = ChangeDir };
        if (accepted)
        {
            var blobs = new JsonObject();
            foreach (var d in Docs)
            {
                blobs[d] = _git.BlobAt(_master, "main", $"{ChangeDir}/{d}.md");
            }

            data["accepted"] = blobs;
        }

        return new ActivityContext("greeting", 1, "implement", data);
    }

    [Fact]
    public void No_drift_when_blobs_match() => Assert.Null(_reconcile.DriftEvent(Context()));

    [Fact]
    public void No_drift_event_before_acceptance()
    {
        TestGitFixture.Commit(_master, new() { [$"{ChangeDir}/plan.md"] = "# edited\n" });

        Assert.Null(_reconcile.DriftEvent(Context(accepted: false)));
    }

    [Fact]
    public void Hand_edit_after_accept_is_drift()
    {
        var ctx = Context();
        TestGitFixture.Commit(_master, new() { [$"{ChangeDir}/plan.md"] = "# edited by hand\n" });

        Assert.Equal("draft.changedAfterAccept", _reconcile.DriftEvent(ctx));
    }

    [Fact]
    public void Uncommitted_edit_is_not_drift()
    {
        var ctx = Context();
        TestGitFixture.Write(Path.Combine(_master, ChangeDir, "plan.md"), "# edited but not committed\n");

        Assert.Null(_reconcile.DriftEvent(ctx));
    }

    [Fact]
    public void A_document_missing_at_the_ref_is_drift()
    {
        var ctx = Context();
        TestGitFixture.Git(_master, "rm", "-q", $"{ChangeDir}/spec.md");
        TestGitFixture.Git(_master, "commit", "-q", "-m", "docs: drop the spec");

        Assert.Equal("draft.changedAfterAccept", _reconcile.DriftEvent(ctx));
    }

    [Fact]
    public void An_accepted_record_missing_a_document_is_drift()
    {
        var ctx = Context();
        ctx.Obj("accepted")!.Remove("spec");

        Assert.Equal("draft.changedAfterAccept", _reconcile.DriftEvent(ctx));
    }

    [Fact]
    public void Reads_do_not_switch_the_checkout()
    {
        var ctx = Context();
        TestGitFixture.Git(_master, "checkout", "-q", "-b", "elsewhere");

        Assert.Null(_reconcile.DriftEvent(ctx));
        Assert.NotNull(_git.Tip(_master, "main"));
        Assert.Null(_git.Tip(_master, "no-such-branch"));
        Assert.Empty(_git.ChangedFiles(_master, "main", "elsewhere"));
        Assert.Equal("elsewhere", _git.CurrentBranch(_master));
    }

    [Fact]
    public void BlobAt_is_null_for_an_absent_path()
    {
        Assert.Null(_git.BlobAt(_master, "main", $"{ChangeDir}/nope.md"));
    }

    [Fact]
    public void ChangedFiles_lists_the_files_between_two_revs()
    {
        var before = _git.Tip(_master, "main")!;
        TestGitFixture.Commit(_master, new() { ["a.txt"] = "a\n", ["dir/b.txt"] = "b\n" });
        var after = _git.Tip(_master, "main")!;

        Assert.Equal(["a.txt", "dir/b.txt"], _git.ChangedFiles(_master, before, after).Order().ToArray());
    }

    [Fact]
    public void EnsureBranch_creates_a_missing_branch_without_checkout()
    {
        var tip = _git.Tip(_master, "main");

        _git.EnsureBranch(_master, "fix/greeting", "main");

        Assert.Equal(tip, _git.Tip(_master, "fix/greeting"));
        Assert.Equal("main", _git.CurrentBranch(_master));
    }

    [Fact]
    public void EnsureBranch_leaves_an_existing_branch_alone()
    {
        _git.EnsureBranch(_master, "fix/greeting", "main");
        TestGitFixture.Commit(_master, new() { ["a.txt"] = "a\n" });
        var mainTip = _git.Tip(_master, "main");

        _git.EnsureBranch(_master, "main", "fix/greeting");

        Assert.Equal(mainTip, _git.Tip(_master, "main"));
    }

    [Fact]
    public void EnsureBranch_throws_when_the_ref_does_not_exist()
    {
        Assert.Throws<Hoshin.Workflow.Common.CouldNotRunException>(() => _git.EnsureBranch(_master, "fix/x", "no-such-ref"));
    }

    [Fact]
    public void Commit_commits_on_the_expected_branch()
    {
        TestGitFixture.Write(Path.Combine(_master, "a.txt"), "a\n");

        var outcome = _git.Commit(_master, "main", ["a.txt"], ["feat: a"]);

        Assert.True(outcome.Ok);
        Assert.Equal(_git.Tip(_master, "main"), outcome.Sha);
    }

    [Fact]
    public void Commit_refuses_the_wrong_branch()
    {
        TestGitFixture.Git(_master, "checkout", "-q", "-b", "elsewhere");
        TestGitFixture.Write(Path.Combine(_master, "a.txt"), "a\n");
        var tip = _git.Tip(_master, "elsewhere");

        var outcome = _git.Commit(_master, "main", ["a.txt"], ["feat: a"]);

        Assert.False(outcome.Ok);
        Assert.Contains("main", outcome.Error);
        Assert.Contains("elsewhere", outcome.Error);
        Assert.Equal(tip, _git.Tip(_master, "elsewhere"));
    }

    [Fact]
    public void Commit_refuses_a_detached_head()
    {
        TestGitFixture.Git(_master, "checkout", "-q", "--detach");

        var outcome = _git.Commit(_master, "main", ["a.txt"], ["feat: a"]);

        Assert.False(outcome.Ok);
        Assert.Contains("detached", outcome.Error);
    }

    [Fact]
    public void A_nonexistent_repo_throws_instead_of_reporting_drift()
    {
        var ctx = Context();
        ctx.Data["masterRepo"] = Path.Combine(_tmp.Path, "no-such-repo");

        Assert.ThrowsAny<Exception>(() => _reconcile.DriftEvent(ctx));
    }

    [Fact]
    public void A_nonexistent_rev_throws_instead_of_reporting_drift()
    {
        var ctx = Context();
        ctx.Data["masterBranch"] = "no-such-branch";

        Assert.Throws<Hoshin.Workflow.Common.CouldNotRunException>(() => _reconcile.DriftEvent(ctx));
    }

    [Fact]
    public void A_backslash_or_trailing_slash_changeDir_is_normalized()
    {
        var ctx = Context();
        ctx.Data["changeDir"] = ChangeDir.Replace('/', '\\') + "\\";

        Assert.Null(_reconcile.DriftEvent(ctx));
    }

    [Fact]
    public void EnsureBranch_rejects_names_git_would_read_as_options()
    {
        Assert.Throws<ArgumentException>(() => _git.EnsureBranch(_master, "-x", "main"));
        Assert.Throws<ArgumentException>(() => _git.EnsureBranch(_master, "fix/x", "-x"));
        Assert.Null(_git.Tip(_master, "-x"));
    }

    [Fact]
    public void EnsureBranch_rejects_a_name_git_refuses()
    {
        Assert.Throws<Hoshin.Workflow.Common.CouldNotRunException>(() => _git.EnsureBranch(_master, "bad..name", "main"));
    }

    [Fact]
    public void EnsureBranch_returns_quietly_when_a_concurrent_launch_created_the_branch()
    {
        var racing = new RacingCommitter(_client, _master);
        var git = new ChangeGit(_client, _client, _client, racing);

        git.EnsureBranch(_master, "fix/race", "main");

        Assert.NotNull(git.Tip(_master, "fix/race"));
    }

    private sealed class RacingCommitter(IGitCommitter inner, string repo) : IGitCommitter
    {
        public GitCommitOutcome CommitPaths(string dir, IReadOnlyList<string> paths, IReadOnlyList<string> paragraphs) => inner.CommitPaths(dir, paths, paragraphs);

        public GitCommitOutcome CommitEmpty(string dir, IReadOnlyList<string> paragraphs) => inner.CommitEmpty(dir, paragraphs);

        public GitResult ResetMixed(string dir, string rev) => inner.ResetMixed(dir, rev);

        public GitResult Push(string dir, string remote, string refSpec) => inner.Push(dir, remote, refSpec);

        public GitResult CreateBranch(string dir, string branch, string fromRef)
        {
            inner.CreateBranch(repo, branch, fromRef);
            return inner.CreateBranch(dir, branch, fromRef);
        }
    }

    [Fact]
    public void CreateBranch_called_directly_refuses_a_dash_name_and_creates_nothing()
    {
        IGitCommitter committer = _client;
        var before = _client.BranchNames(_master);

        Assert.Throws<Hoshin.Workflow.Common.CouldNotRunException>(() => committer.CreateBranch(_master, "-x", "main"));
        Assert.Throws<Hoshin.Workflow.Common.CouldNotRunException>(() => committer.CreateBranch(_master, "--delete", "main"));

        Assert.Equal(before, _client.BranchNames(_master));
    }

    [Fact]
    public void CreateBranch_accepts_the_double_dash_form_for_a_normal_name()
    {
        IGitCommitter committer = _client;

        Assert.True(committer.CreateBranch(_master, "fix/dd", "main").Ok);
        Assert.NotNull(_client.CommitOf(_master, "refs/heads/fix/dd"));
    }

    [Fact]
    public void ProcessGitClient_creates_a_branch_and_reads_a_blob_id()
    {
        var created = _client.CreateBranch(_master, "side", "main");

        Assert.True(created.Ok);
        Assert.Equal(_client.CommitOf(_master, "main"), _client.CommitOf(_master, "refs/heads/side"));
        Assert.Matches("^[0-9a-f]{40,64}$", _client.BlobId(_master, "side", $"{ChangeDir}/plan.md"));
        Assert.Null(_client.BlobId(_master, "side", "absent.md"));
        Assert.False(_client.CreateBranch(_master, "side", "main").Ok);
    }
}

public sealed class ReconcileWiringTests
{
    private sealed class Capture : Microsoft.Extensions.Hosting.IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [Fact]
    public async Task The_host_composition_resolves_ChangeGit_and_Reconcile()
    {
        ChangeGit? git = null;
        Reconcile? reconcile = null;
        await using var host = await HostFixture.Start(extra: b =>
            Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton<Microsoft.Extensions.Hosting.IHostedService>(b.Services, sp =>
            {
                git = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<ChangeGit>(sp);
                reconcile = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<Reconcile>(sp);
                return new Capture();
            }));

        Assert.NotNull(git);
        Assert.NotNull(reconcile);
    }
}
