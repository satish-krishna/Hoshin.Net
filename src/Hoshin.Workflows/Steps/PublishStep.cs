using System.Text.Json.Nodes;
using Hoshin.Workflow.Changes;
using Hoshin.Workflow.Documents;
using Hoshin.Workflow.Engine;
using Hoshin.Workflow.Git;
using Hoshin.Workflows.Activities;
using Hoshin.Workflows.Git;
using Microsoft.Extensions.Logging;
using Shokunin.Statecharts.Runtime;

namespace Hoshin.Workflows.Steps;

/// <summary>
/// Publishes a change: re-runs every plan task's test command on the clean product branch tip, then pushes the product branch and the master branch
/// and opens one pull request for each, in the order and with the checks <c>ChangeDoneStep</c> uses for several repositories. The product repository comes first
/// because the master pull request's body lists the product pull request; every remote and sign-in check runs before the first push, so a refusal leaves nothing half published.
/// Idempotent: a branch whose remote tip is already its local tip is not pushed again, and an open pull request is reused. When every branch is pushed and
/// every pull request is open, nothing is tested or pushed. The test commands run through <see cref="IAllowListedCommandRunner"/>, which gives the child no token;
/// the credentials a push needs reach only the <c>git push</c> process, through <see cref="IGitCommitter.Push"/>.
/// </summary>
public sealed class BranchPublisher(
    Reconcile reconcile,
    ChangeGit git,
    PlanReader planReader,
    IGitRunner gitRunner,
    IGitQuery query,
    IGitBranches branches,
    IGitStatus status,
    IGitCommitter committer,
    IPullRequestClient pullRequests,
    IAllowListedCommandRunner runner,
    ScopeRules scopes)
{
    private const string Remote = "origin";
    private static readonly TimeSpan TestTimeout = TimeSpan.FromMinutes(10);

    /// <summary>
    /// <c>publish.succeeded</c> with <c>prUrl</c> (the product pull request) and <c>masterPrUrl</c> (the master repository's, absent when the master repository and
    /// branch are the product's), <c>publish.failed</c> with <c>lastError</c> when a test, a remote or sign-in check, a push or a pull request fails, or
    /// <c>draft.changedAfterAccept</c> on drift, which is checked before anything is read or run. A checkout on another branch or with uncommitted files (checked only when something is left to publish)
    /// throws, which <see cref="PublishStep"/> turns into <c>step.error</c>: the tests would not run on what is pushed.
    /// </summary>
    public ActivityResult Publish(ActivityContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (reconcile.DriftEvent(ctx) is { } drift)
        {
            return ActivityResult.Raise(drift);
        }

        var repo = ctx.Str("repo");
        var targets = Targets(ctx);
        if (targets.All(t => t.Done))
        {
            return Succeeded(targets);
        }

        RequireCleanBranch(repo, ctx.Str("branch"));

        var problem = FailingTest(ctx, repo) ?? targets.Select(Preflight).FirstOrDefault(p => p is not null);
        if (problem is not null)
        {
            return Failed(ctx, problem);
        }

        var title = Title(ctx);
        var urls = new List<string>();
        for (var i = 0; i < targets.Count; i++)
        {
            var (pr, error) = Ship(ctx, targets[i], title, urls, targets.Count);
            if (pr is null)
            {
                return Failed(ctx, error!);
            }

            urls.Add($"- {targets[i].Name}: {pr.Url}");
            targets[i] = targets[i] with { Pr = pr };
        }

        return Succeeded(targets);
    }

    private void RequireCleanBranch(string repo, string branch)
    {
        var current = git.CurrentBranch(repo);
        if (!string.Equals(current, branch, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"{repo} is on {(current is null ? "a detached HEAD" : $"branch '{current}'")}, not the change branch '{branch}'; refusing to publish.");
        }

        if (status.DirtyPaths(repo) is { Count: > 0 } dirty)
        {
            throw new InvalidOperationException($"{repo} has uncommitted files, so its tests would not run on what is pushed: {string.Join(", ", dirty)}");
        }
    }

    /// <summary>The branches to publish, product first: the product branch, then the master branch unless it is the same branch of the same repository.</summary>
    private List<Target> Targets(ActivityContext ctx)
    {
        var (repo, branch) = (ctx.Str("repo"), ctx.Str("branch"));
        var (master, masterBranch) = (ctx.Str("masterRepo"), ctx.Str("masterBranch"));
        var targets = new List<Target> { Inspect("the product repository", repo, branch, ctx.Str("base")) };
        var same = string.Equals(Path.GetFullPath(repo), Path.GetFullPath(master), StringComparison.OrdinalIgnoreCase)
            && string.Equals(branch, masterBranch, StringComparison.Ordinal);
        if (!same)
        {
            targets.Add(Inspect("the master repository", master, masterBranch, branches.BaseBranch(master) ?? ctx.Str("base")));
        }

        return targets;
    }

    private Target Inspect(string name, string repo, string branch, string baseBranch)
    {
        var tip = git.Tip(repo, branch) ?? throw new InvalidOperationException($"{repo} has no branch '{branch}'.");
        return new Target(name, repo, branch, baseBranch, tip, RemoteBranch.Inspect(gitRunner, query, branches, name, repo, branch, tip), pullRequests.OpenPullRequest(repo, branch));
    }

    private string? Preflight(Target target) =>
        target.Remote.Problem ?? pullRequests.SignInProblem(target.Repo, pullRequests.HostOf(gitRunner.Out(target.Repo, ["remote", "get-url", Remote]) ?? ""));

    /// <summary>Pushes the branch unless its remote tip is already the local tip, then reuses its open pull request or opens one.</summary>
    private (PullRequestRef? Pr, string? Error) Ship(ActivityContext ctx, Target target, string title, List<string> others, int total)
    {
        if (!target.Pushed)
        {
            var push = committer.Push(target.Repo, Remote, $"refs/heads/{target.Branch}:refs/heads/{target.Branch}");
            if (!push.Ok)
            {
                return (null, $"pushing {target.Branch} in {target.Name} failed (a pre-push hook, or the remote refused it): {TaskCommitHelpers.Squash(string.IsNullOrEmpty(push.Stderr) ? push.Stdout : push.Stderr)}");
            }
        }

        if (target.Pr is not null)
        {
            return (target.Pr, null);
        }

        var opened = pullRequests.OpenNew(target.Repo, new OpenPullRequestInput(target.Base, target.Branch, title, Body(ctx, others, total)));
        return opened.PullRequest is { } pr
            ? (pr, null)
            : (null, $"opening the pull request in {target.Name} failed: {TaskCommitHelpers.Squash(opened.Error ?? "no reason given")}");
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

    /// <summary>The title <c>ChangeDoneStep</c> gives: the intent's title through the naming template the master repository's base branch declares.</summary>
    private string Title(ActivityContext ctx)
    {
        var (master, system, dir) = (ctx.Str("masterRepo"), ctx.Str("system"), ctx.Str("changeDir").Replace('\\', '/').TrimEnd('/'));
        var path = $"{dir}/intent.md";
        var intentTitle = FrontMatter.TryGetScalar(git.ReadAt(master, ctx.Str("masterBranch"), path), path, "title") ?? "";
        return PullRequestTitles.Render(
            branches,
            query,
            master,
            branches.BaseBranch(master) ?? ctx.Str("base"),
            system,
            ctx.EntityId,
            intentTitle,
            TaskCommits.WorkType(ctx.Str("branch")),
            scopes.ChangeScope(master, system, Path.Combine(master, dir)));
    }

    private static string Body(ActivityContext ctx, List<string> others, int total)
    {
        var intro = $"Change `{ctx.EntityId}` of system `{ctx.Str("system")}`, built with hoshin.";
        var where = total == 1 || others.Count > 0 ? "this pull request" : "the master repository's pull request";
        var list = others.Count == 0 ? "" : $"\n\nThe change's pull requests:\n{string.Join('\n', others)}";
        return $"{intro} Its intent, spec, plan, build logs and review are in {where}.{list}";
    }

    private static ActivityResult Succeeded(List<Target> targets)
    {
        var payload = new JsonObject { ["prUrl"] = targets[0].Pr!.Url, ["problems"] = new JsonArray() };
        if (targets.Count > 1)
        {
            payload["masterPrUrl"] = targets[1].Pr!.Url;
        }

        return ActivityResult.Raise("publish.succeeded", payload);
    }

    private static ActivityResult Failed(ActivityContext ctx, string error) =>
        ActivityResult.Raise("publish.failed", new JsonObject
        {
            ["lastError"] = error,
            ["stuckFrom"] = ctx.State,
            ["problems"] = new JsonArray(JsonValue.Create(error)),
        });

    /// <summary>A branch to publish, as the local repository and its remote hold it.</summary>
    private sealed record Target(string Name, string Repo, string Branch, string Base, string Tip, RemoteBranchState Remote, PullRequestRef? Pr)
    {
        public bool Pushed => string.Equals(Remote.Head, Tip, StringComparison.Ordinal);

        public bool Done => Remote.Problem is null && Pushed && Pr is not null;
    }
}

/// <summary>The activity (<c>publish</c>) the chart's <c>publish</c> state runs after a clean review. The decisions are <see cref="BranchPublisher"/>'s.</summary>
public sealed class PublishStep(ILogger<PublishStep> logger, IEntityStore entities, BranchPublisher publisher) : ActivityStep(logger, entities)
{
    /// <summary>The activity id the chart's <c>publish</c> state names.</summary>
    public const string Id = "publish";

    /// <inheritdoc />
    protected override Task<ActivityResult> Run(ActivityContext ctx, CancellationToken ct) => Task.FromResult(publisher.Publish(ctx));
}
