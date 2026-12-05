using System.Text.Json.Nodes;
using Hoshin.Workflows.Activities;
using Hoshin.Workflows.Git;
using Hoshin.Workflow.Documents;
using Microsoft.Extensions.Logging;
using Shokunin.Statecharts.Runtime;

namespace Hoshin.Workflows.Steps;

/// <summary>
/// Starts a task where git says it stands. It reconciles first (a hand edit made while the change waited for the repository is caught here), creates the
/// change branch from the base when it is missing, then tells the chart whether the task has signatures to stub and whether its tests are already committed.
/// </summary>
public sealed class TaskStarter(Reconcile reconcile, ChangeGit git, PlanReader planReader, TaskCommits commits)
{
    /// <summary>The attempt limit written when the entity carries no <c>maxAttempts</c>.</summary>
    public const int DefaultMaxAttempts = 3;

    /// <summary>
    /// Raises <c>draft.changedAfterAccept</c> on drift. Otherwise it reads where the change stands from git: the first plan task without a work commit is the
    /// task to start, and <c>task.ready</c> carries <c>taskIndex</c>, <c>task</c>, <c>taskCount</c>, <c>attempt = 0</c> and <c>maxAttempts</c>. When every task already
    /// has a work commit it raises <c>tasks.done</c> with the same counters, so a change stopped after the last task goes back to review and not to a task that does not exist.
    /// Both events write <c>judgedKey</c> = the <c>run.key</c> found on entry, which retires a run that timed out unanswered, so its late <c>kata.done</c> cannot judge the retried step.
    /// Writing <c>attempt = 0</c> every time is right: each way into this state starts a task's attempts afresh. A task whose stubs are already committed
    /// reports no signatures, so a retry never asks for a second stubs commit.
    /// </summary>
    public ActivityResult Start(ActivityContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (reconcile.DriftEvent(ctx) is { } drift)
        {
            return ActivityResult.Raise(drift);
        }

        var repo = ctx.Str("repo");
        var branch = ctx.Str("branch");
        var baseRef = ctx.Str("base");
        git.EnsureBranch(repo, branch, baseRef);

        var tasks = AcceptedPlan.Tasks(git, planReader, ctx);
        var index = commits.FirstUnfinished(repo, branch, baseRef, tasks);
        var payload = new JsonObject
        {
            ["taskIndex"] = index,
            ["taskCount"] = tasks.Count,
            ["attempt"] = 0,
            ["maxAttempts"] = ctx.Int("maxAttempts", DefaultMaxAttempts),
        };
        if (ctx.RunKey is { Length: > 0 } priorKey)
        {
            payload["judgedKey"] = priorKey;
        }

        if (index >= tasks.Count)
        {
            return ActivityResult.Raise("tasks.done", payload);
        }

        payload["task"] = TaskState(repo, branch, baseRef, tasks[index]);
        return ActivityResult.Raise("task.ready", payload);
    }

    private JsonObject TaskState(string repo, string branch, string baseRef, ParsedTask task)
    {
        var stubsCommitted = commits.Has(repo, branch, baseRef, task.Id, TaskCommits.Stubs);
        return new JsonObject
        {
            ["id"] = task.Id,
            ["hasSignatures"] = task.Signatures.Count > 0 && !stubsCommitted,
            ["testsCommitted"] = commits.Has(repo, branch, baseRef, task.Id, TaskCommits.Test),
        };
    }
}

/// <summary>The activity (<c>task-start</c>) the chart's <c>taskStart</c> state runs. The decisions are <see cref="TaskStarter"/>'s.</summary>
public sealed class TaskStartStep(ILogger<TaskStartStep> logger, IEntityStore entities, TaskStarter starter) : ActivityStep(logger, entities)
{
    /// <summary>The activity id the chart's <c>taskStart</c> state names.</summary>
    public const string Id = "task-start";

    /// <inheritdoc />
    protected override Task<ActivityResult> Run(ActivityContext ctx, CancellationToken ct) => Task.FromResult(starter.Start(ctx));
}
