using System.Text.Json.Nodes;
using Hoshin.Workflow.Documents;
using Hoshin.Workflow.Engine;
using Hoshin.Workflow.Git;
using Hoshin.Workflows.Activities;
using Hoshin.Workflows.Git;
using Microsoft.Extensions.Logging;
using Shokunin.Statecharts.Runtime;

namespace Hoshin.Workflows.Steps;

/// <summary>
/// Publishes the change branch: re-runs every plan task's test command on the branch tip, pushes the branch, and opens one pull request.
/// Idempotent: a remote branch already at the local tip with an open pull request for it gives <c>publish.succeeded</c> without testing or pushing.
/// The test commands run through <see cref="IAllowListedCommandRunner"/>, which gives the child no token; the credentials a push needs
/// reach only the <c>git push</c> process, through <see cref="IGitCommitter.Push"/>.
/// </summary>
public sealed class BranchPublisher(
    Reconcile reconcile,
    ChangeGit git,
    PlanReader planReader,
    IGitRunner gitRunner,
    IGitCommitter committer,
    IPullRequestClient pullRequests,
    IAllowListedCommandRunner runner)
{
    private const string Remote = "origin";
    private static readonly TimeSpan TestTimeout = TimeSpan.FromMinutes(10);

    /// <summary>
    /// <c>publish.succeeded</c> with <c>prUrl</c>, <c>publish.failed</c> with <c>lastError</c> when a test, the sign-in check, the push or the pull request fails,
    /// or <c>draft.changedAfterAccept</c> on drift, which is checked before anything is read or run. A checkout on another branch throws, which
    /// <see cref="PublishStep"/> turns into <c>step.error</c>: the tests would not run on the branch being published.
    /// </summary>
    public ActivityResult Publish(ActivityContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (reconcile.DriftEvent(ctx) is { } drift)
        {
            return ActivityResult.Raise(drift);
        }

        var repo = ctx.Str("repo");
        var branch = ctx.Str("branch");
        var current = git.CurrentBranch(repo);
        if (!string.Equals(current, branch, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"{repo} is on {(current is null ? "a detached HEAD" : $"branch '{current}'")}, not the change branch '{branch}'; refusing to publish.");
        }

        var tip = git.Tip(repo, branch) ?? throw new InvalidOperationException($"{repo} has no branch '{branch}'.");
        var pushed = RemoteTip(repo, branch) is { } remote && string.Equals(remote, tip, StringComparison.Ordinal);
        var existing = pullRequests.OpenPullRequest(repo, branch);
        if (pushed && existing is not null)
        {
            return Succeeded(existing);
        }

        var problem = FailingTest(ctx, repo) ?? SignInProblem(repo) ?? (pushed ? null : Push(repo, branch));
        if (problem is not null)
        {
            return Failed(ctx, problem);
        }

        if (existing is not null)
        {
            return Succeeded(existing);
        }

        var opened = pullRequests.OpenNew(repo, new OpenPullRequestInput(ctx.Str("base"), branch, Title(ctx), Body(ctx)));
        return opened.PullRequest is { } pr
            ? Succeeded(pr)
            : Failed(ctx, $"opening the pull request failed: {TaskCommitHelpers.Squash(opened.Error ?? "no reason given")}");
    }

    private string? SignInProblem(string repo) =>
        pullRequests.SignInProblem(repo, pullRequests.HostOf(gitRunner.Out(repo, ["remote", "get-url", Remote]) ?? ""));

    private string? Push(string repo, string branch)
    {
        var push = committer.Push(repo, Remote, $"refs/heads/{branch}:refs/heads/{branch}");
        return push.Ok
            ? null
            : $"pushing {branch} failed (a pre-push hook, or the remote refused it): {TaskCommitHelpers.Squash(string.IsNullOrEmpty(push.Stderr) ? push.Stdout : push.Stderr)}";
    }

    /// <summary>The first plan task whose test command does not pass on the checkout, described, or null when every one passes.</summary>
    private string? FailingTest(ActivityContext ctx, string repo)
    {
        foreach (var task in AcceptedPlan.Tasks(git, planReader, ctx))
        {
            var argv = task.Test is { Length: > 0 } test
                ? test
                : throw new InvalidOperationException($"task {task.Id} has no test command.");
            var result = runner.Run(repo, argv, TestTimeout);
            if (!result.Ok)
            {
                return CommandFailure.Describe(argv, result, TestTimeout, $"does not pass for task {task.Id}");
            }
        }

        return null;
    }

    /// <summary>The commit <paramref name="branch"/> points to on the remote, or null when it is not there or the remote cannot be asked (a push then settles it).</summary>
    private string? RemoteTip(string repo, string branch)
    {
        var line = gitRunner.Out(repo, ["ls-remote", Remote, $"refs/heads/{branch}"]);
        var sha = line?.Split(['\t', ' '], 2)[0];
        return string.IsNullOrEmpty(sha) ? null : sha;
    }

    private string Title(ActivityContext ctx)
    {
        var dir = ctx.Str("changeDir").Replace('\\', '/').TrimEnd('/');
        var path = $"{dir}/intent.md";
        var title = FrontMatter.TryGetScalar(git.ReadAt(ctx.Str("masterRepo"), ctx.Str("masterBranch"), path), path, "title");
        return string.IsNullOrWhiteSpace(title) ? ctx.EntityId : title;
    }

    private static string Body(ActivityContext ctx) =>
        $"Change `{ctx.EntityId}` of system `{ctx.OptStr("system") ?? "unknown"}`, built with hoshin. Its intent, spec, plan, build logs and review are in the master repository.";

    private static ActivityResult Succeeded(PullRequestRef pr) =>
        ActivityResult.Raise("publish.succeeded", new JsonObject { ["prUrl"] = pr.Url, ["problems"] = new JsonArray() });

    private static ActivityResult Failed(ActivityContext ctx, string error) =>
        ActivityResult.Raise("publish.failed", new JsonObject
        {
            ["lastError"] = error,
            ["stuckFrom"] = ctx.State,
            ["problems"] = new JsonArray(JsonValue.Create(error)),
        });
}

/// <summary>The activity (<c>publish</c>) the chart's <c>publish</c> state runs after a clean review. The decisions are <see cref="BranchPublisher"/>'s.</summary>
public sealed class PublishStep(ILogger<PublishStep> logger, IEntityStore entities, BranchPublisher publisher) : ActivityStep(logger, entities)
{
    /// <summary>The activity id the chart's <c>publish</c> state names.</summary>
    public const string Id = "publish";

    /// <inheritdoc />
    protected override Task<ActivityResult> Run(ActivityContext ctx, CancellationToken ct) => Task.FromResult(publisher.Publish(ctx));
}
