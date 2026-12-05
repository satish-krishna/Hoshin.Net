using System.Text.Json.Nodes;
using Hoshin.Workflow.Documents;
using Hoshin.Workflow.Engine;
using Hoshin.Workflows.Activities;
using Hoshin.Workflows.Git;
using Microsoft.Extensions.Logging;
using Shokunin.Statecharts.Runtime;

namespace Hoshin.Workflows.Steps;

/// <summary>
/// The judge after the implement run. It reconciles with git, then rejects any change to a test file fixed at Red or owned by an earlier task, runs the
/// task's test command in the product checkout, and commits the work with the task's trailers when the tests pass. Every outcome carries <c>judgedKey</c>.
/// </summary>
public sealed class GreenJudge(
    Reconcile reconcile,
    ChangeGit git,
    PlanReader planReader,
    TaskCommits commits,
    IAllowListedCommandRunner runner)
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromMinutes(10);

    /// <summary>
    /// <c>task.passed</c> once the work is committed (a second run finds the commit and runs nothing), <c>task.failed</c> with every problem found,
    /// <c>task.blocked</c> when the run asked a question in a step that cannot be answered, or <c>draft.changedAfterAccept</c> on drift,
    /// which is checked before anything is read or committed.
    /// </summary>
    public ActivityResult Judge(ActivityContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var judgedKey = ctx.RunKey;
        if (reconcile.DriftEvent(ctx) is { } drift)
        {
            return ActivityResult.Raise(drift, new JsonObject { ["judgedKey"] = judgedKey });
        }

        var repo = ctx.Str("repo");
        var branch = ctx.Str("branch");
        var current = git.CurrentBranch(repo);
        if (!string.Equals(current, branch, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"{repo} is on {(current is null ? "a detached HEAD" : $"branch '{current}'")}, not the change branch '{branch}'; refusing to judge the work.");
        }

        var tasks = AcceptedPlan.Tasks(git, planReader, ctx);
        var index = ctx.Int("taskIndex");
        var task = CurrentTask(tasks, index);
        var baseRef = ctx.Str("base");
        if (commits.Has(repo, branch, baseRef, task.Id, TaskCommits.Work))
        {
            return Passed(index, judgedKey);
        }

        if (Asked(ctx))
        {
            return Blocked(ctx, judgedKey, $"the implement run for task {task.Id} asked a question, and this step cannot be answered");
        }

        var changed = git.ChangesSince(repo, RunHead(ctx));
        var locked = FixedTests(repo, branch, baseRef, tasks, index);
        if (changed.Where(locked.Contains).ToList() is { Count: > 0 } edited)
        {
            return Failed(ctx, judgedKey, [$"the implement run changed test files fixed at Red or owned by an earlier task: {string.Join(", ", edited)}"]);
        }

        var argv = task.Test is { Length: > 0 } test
            ? test
            : throw new InvalidOperationException($"task {task.Id} has no test command; the plan check refuses a testable task like this.");

        var result = runner.Run(repo, argv, TestTimeout);
        if (!result.Ok)
        {
            return Failed(ctx, judgedKey, [$"`{string.Join(' ', argv)}` does not pass:\n{result.Tail()}"]);
        }

        var commit = git.CommitMarker(repo, branch, changed, TaskCommits.Paragraphs(TaskCommits.WorkSubject(branch, task.Id, task.Name), task.Id, TaskCommits.Work));
        return commit.Ok
            ? Passed(index, judgedKey)
            : throw new InvalidOperationException($"could not commit the work in {repo}: {commit.Error}");
    }

    private static ParsedTask CurrentTask(List<ParsedTask> tasks, int index) =>
        index >= 0 && index < tasks.Count
            ? tasks[index]
            : throw new InvalidOperationException($"taskIndex {index} is outside the accepted plan's {tasks.Count} tasks.");

    private static bool Asked(ActivityContext ctx) =>
        ctx.Obj("kata")?["asked"] is JsonValue a && a.TryGetValue<bool>(out var asked) && asked;

    private static string RunHead(ActivityContext ctx) =>
        ctx.Obj("run")?["head"] is JsonValue h && h.TryGetValue<string>(out var head)
            ? head
            : throw new InvalidOperationException("Entity data has no run.head: there is no start commit to compare the work with.");

    /// <summary>
    /// The test files no implement run may change, read from git: for this task and every earlier task in the plan, the test files (by that task's own test rule)
    /// that the branch changed up to the task's <c>Hoshin-Step: test</c> commit. A task without a test commit yet contributes nothing.
    /// </summary>
    private HashSet<string> FixedTests(string repo, string branch, string baseRef, List<ParsedTask> tasks, int index)
    {
        var locked = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i <= index; i++)
        {
            var task = tasks[i];
            if (commits.Find(repo, branch, baseRef, task.Id, TaskCommits.Test) is { } sha)
            {
                locked.UnionWith(git.ChangedSinceBase(repo, baseRef, sha).Where(p => TaskPaths.IsTest(task, p)));
            }
        }

        return locked;
    }

    private static ActivityResult Passed(int index, string? judgedKey) =>
        ActivityResult.Raise("task.passed", new JsonObject { ["taskIndex"] = index + 1, ["attempt"] = 0, ["problems"] = new JsonArray(), ["judgedKey"] = judgedKey });

    private static ActivityResult Failed(ActivityContext ctx, string? judgedKey, List<string> problems) =>
        ActivityResult.Raise("task.failed", new JsonObject
        {
            ["attempt"] = ctx.Int("attempt") + 1,
            ["problems"] = new JsonArray([.. problems.Select(p => (JsonNode?)JsonValue.Create(p))]),
            ["lastError"] = string.Join('\n', problems),
            ["stuckFrom"] = ctx.State,
            ["judgedKey"] = judgedKey,
        });

    private static ActivityResult Blocked(ActivityContext ctx, string? judgedKey, string problem) =>
        ActivityResult.Raise("task.blocked", new JsonObject
        {
            ["problems"] = new JsonArray(JsonValue.Create(problem)),
            ["lastError"] = problem,
            ["stuckFrom"] = ctx.State,
            ["judgedKey"] = judgedKey,
        });
}

/// <summary>The activity (<c>judge-green</c>) the chart's <c>judgeGreen</c> state runs after the implement run reports done. The decisions are <see cref="GreenJudge"/>'s.</summary>
public sealed class JudgeGreenStep(ILogger<JudgeGreenStep> logger, IEntityStore entities, GreenJudge judge) : ActivityStep(logger, entities)
{
    /// <summary>The activity id the chart's <c>judgeGreen</c> state names.</summary>
    public const string Id = "judge-green";

    /// <inheritdoc />
    protected override Task<ActivityResult> Run(ActivityContext ctx, CancellationToken ct) => Task.FromResult(judge.Judge(ctx));
}
