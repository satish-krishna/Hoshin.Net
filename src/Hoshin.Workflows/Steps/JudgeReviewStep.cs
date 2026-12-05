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
/// The judge after the review run. It reconciles with git, validates the review document the run wrote in the master working tree
/// (<c>build/review.md</c> in the change folder), commits it on the master branch, and routes on the latest review's findings.
/// Every outcome carries <c>judgedKey</c>.
/// </summary>
public sealed class ReviewJudge(Reconcile reconcile, ChangeGit git, IGitStatus status, ReviewReader reviewReader, PlanReader planReader)
{
    private const string HighSeverity = "high";

    /// <summary>
    /// <c>review.clean</c> when the latest review has no findings, <c>review.high</c> when any is <c>high</c>, else <c>review.findings</c>; <c>problems</c> holds
    /// one line per finding (its id and first line). A review document already committed with the same content is not committed again, and the same
    /// outcome is raised. The review must cover the current tip of the change branch (<see cref="ReviewCoverage"/>), or this throws as well. <c>draft.changedAfterAccept</c> on drift is checked before anything is read or committed. A checkout on another branch, a missing
    /// or invalid review throws, which <see cref="JudgeReviewStep"/> turns into <c>step.error</c>.
    /// </summary>
    public ActivityResult Judge(ActivityContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var judgedKey = ctx.RunKey;
        if (reconcile.DriftEvent(ctx) is { } drift)
        {
            return ActivityResult.Raise(drift, new JsonObject { ["judgedKey"] = judgedKey });
        }

        var master = ctx.Str("masterRepo");
        var branch = ctx.Str("masterBranch");
        var current = git.CurrentBranch(master);
        if (!string.Equals(current, branch, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"{master} is on {(current is null ? "a detached HEAD" : $"branch '{current}'")}, not the master branch '{branch}'; refusing to judge the review.");
        }

        var path = $"{ctx.Str("changeDir").Replace('\\', '/').TrimEnd('/')}/build/review.md";
        var full = Path.Combine(master, path);
        if (!File.Exists(full))
        {
            throw new InvalidOperationException($"the review run did not write {path}.");
        }

        var read = reviewReader.Read(File.ReadAllText(full), path);
        if (read.Problems.Count > 0)
        {
            throw new InvalidOperationException($"the review is invalid: {TaskCommitHelpers.Squash(string.Join("; ", read.Problems.Select(p => $"{p.File}:{p.Line}: {p.Message}")))}");
        }

        var latest = read.Document.Reviews.LastOrDefault()
            ?? throw new InvalidOperationException($"{path} holds no review section.");

        if (Uncovered(ctx, latest) is { } stale)
        {
            throw new InvalidOperationException(stale);
        }

        var committed = git.BlobAt(master, branch, path) is not null && !status.DiffersFromHead(master, path);
        if (!committed)
        {
            var commit = git.Commit(master, branch, [path], [$"docs({ctx.EntityId}): review {latest.Number}", "Generated-By: hoshin"]);
            if (!commit.Ok)
            {
                throw new InvalidOperationException($"could not commit the review in {master}: {commit.Error}");
            }
        }

        var evt = latest.Findings.Count == 0
            ? "review.clean"
            : latest.Findings.Any(f => string.Equals(f.Severity, HighSeverity, StringComparison.Ordinal)) ? "review.high" : "review.findings";
        return ActivityResult.Raise(evt, new JsonObject
        {
            ["problems"] = new JsonArray([.. latest.Findings.Select(f => (JsonNode?)JsonValue.Create(Title(f)))]),
            ["judgedKey"] = judgedKey,
        });
    }

    /// <summary>The review's coverage problem: its header must name the current tip of the change branch under the plan's repository name, as the done step requires.</summary>
    private string? Uncovered(ActivityContext ctx, ParsedReviewSection latest)
    {
        var repo = ctx.Str("repo");
        var branch = ctx.Str("branch");
        var tip = git.Tip(repo, branch) ?? throw new InvalidOperationException($"{repo} has no branch '{branch}' to review.");
        var key = AcceptedPlan.Tasks(git, planReader, ctx).Select(t => t.Repo).FirstOrDefault()
            ?? throw new InvalidOperationException("the accepted plan has no task, so there is no repository to review.");
        return ReviewCoverage.Problem(latest, key, tip);
    }

    private static string Title(ParsedFinding finding)
    {
        var first = finding.Text.Trim().Split('\n')[0].Trim();
        return first.Length == 0 ? finding.Id : $"{finding.Id}: {first}";
    }
}

/// <summary>The activity (<c>judge-review</c>) the chart's <c>judgeReview</c> state runs after the review run reports done. The decisions are <see cref="ReviewJudge"/>'s.</summary>
public sealed class JudgeReviewStep(ILogger<JudgeReviewStep> logger, IEntityStore entities, ReviewJudge judge) : ActivityStep(logger, entities)
{
    /// <summary>The activity id the chart's <c>judgeReview</c> state names.</summary>
    public const string Id = "judge-review";

    /// <inheritdoc />
    protected override Task<ActivityResult> Run(ActivityContext ctx, CancellationToken ct) => Task.FromResult(judge.Judge(ctx));
}
