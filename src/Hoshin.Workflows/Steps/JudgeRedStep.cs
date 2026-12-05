using System.Text.Json.Nodes;
using Hoshin.Workflow.Documents;
using Hoshin.Workflow.Engine;
using Hoshin.Workflows.Activities;
using Hoshin.Workflows.Git;
using Microsoft.Extensions.Logging;
using Shokunin.Statecharts.Runtime;

namespace Hoshin.Workflows.Steps;

/// <summary>
/// The judge after the write-tests run. It reconciles with git, then checks the run changed only the task's test files, runs the task's test command in the
/// product checkout, and commits the tests with the task's trailers when <see cref="RedClassifier"/> calls the failure valid Red.
/// Every outcome carries <c>judgedKey</c>.
/// </summary>
public sealed class RedJudge(
    Reconcile reconcile,
    ChangeGit git,
    PlanReader planReader,
    TaskCommits commits,
    IAllowListedCommandRunner runner)
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromMinutes(10);

    /// <summary>
    /// <c>red.observed</c> once the tests are committed (a second run finds the commit and runs nothing), <c>red.failed</c> with every problem found,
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
                $"{repo} is on {(current is null ? "a detached HEAD" : $"branch '{current}'")}, not the change branch '{branch}'; refusing to judge the tests.");
        }

        var task = CurrentTask(ctx);
        if (commits.Has(repo, branch, ctx.Str("base"), task.Id, TaskCommits.Test))
        {
            return Observed(judgedKey);
        }

        if (Asked(ctx))
        {
            return Raise("task.blocked", ctx, judgedKey, [$"the write-tests run for task {task.Id} asked a question, and this step cannot be answered"]);
        }

        var head = RunHead(ctx);
        var changed = git.ChangesSince(repo, head);
        var problems = ShapeProblems(task, changed);
        if (problems.Count > 0)
        {
            return Raise("red.failed", ctx, judgedKey, problems);
        }

        if (task.Test is not { Length: > 0 } argv)
        {
            return Raise("red.failed", ctx, judgedKey, [$"task {task.Id} has no test command, so Red cannot be observed"]);
        }

        var result = runner.Run(repo, argv, TestTimeout);
        var red = RedClassifier.Classify(result, TaskPaths.ProductionFiles(task));
        if (!red.IsValidRed)
        {
            return Raise("red.failed", ctx, judgedKey, [$"`{string.Join(' ', argv)}`: {red.Summary}\n{result.Tail()}"]);
        }

        var commit = git.CommitMarker(repo, branch, changed, TaskCommits.Paragraphs(TaskCommits.TestSubject(task.Id), task.Id, TaskCommits.Test));
        return commit.Ok
            ? Observed(judgedKey)
            : throw new InvalidOperationException($"could not commit the tests in {repo}: {commit.Error}");
    }

    private ParsedTask CurrentTask(ActivityContext ctx)
    {
        var tasks = AcceptedPlan.Tasks(git, planReader, ctx);
        var index = ctx.Int("taskIndex");
        return index >= 0 && index < tasks.Count
            ? tasks[index]
            : throw new InvalidOperationException($"taskIndex {index} is outside the accepted plan's {tasks.Count} tasks.");
    }

    private static bool Asked(ActivityContext ctx) =>
        ctx.Obj("kata")?["asked"] is JsonValue a && a.TryGetValue<bool>(out var asked) && asked;

    private static string RunHead(ActivityContext ctx) =>
        ctx.Obj("run")?["head"] is JsonValue h && h.TryGetValue<string>(out var head)
            ? head
            : throw new InvalidOperationException("Entity data has no run.head: there is no start commit to compare the tests with.");

    private static List<string> ShapeProblems(ParsedTask task, IReadOnlyList<string> changed)
    {
        if (changed.Count == 0)
        {
            return [$"the write-tests run changed nothing: task {task.Id} lists tests to write"];
        }

        var allowed = TaskPaths.TestFiles(task).ToHashSet(StringComparer.Ordinal);
        var outside = changed.Where(p => !allowed.Contains(p)).ToList();
        return outside.Count > 0
            ? [$"the write-tests run changed files outside task {task.Id}'s test files: {string.Join(", ", outside)}"]
            : [];
    }

    private static ActivityResult Observed(string? judgedKey) =>
        ActivityResult.Raise("red.observed", new JsonObject { ["problems"] = new JsonArray(), ["judgedKey"] = judgedKey });

    private static ActivityResult Raise(string name, ActivityContext ctx, string? judgedKey, List<string> problems) =>
        ActivityResult.Raise(name, new JsonObject
        {
            ["problems"] = new JsonArray([.. problems.Select(p => (JsonNode?)JsonValue.Create(p))]),
            ["lastError"] = string.Join('\n', problems),
            ["stuckFrom"] = ctx.State,
            ["judgedKey"] = judgedKey,
        });
}

/// <summary>The activity (<c>judge-red</c>) the chart's <c>judgeRed</c> state runs after the write-tests run reports done. The decisions are <see cref="RedJudge"/>'s.</summary>
public sealed class JudgeRedStep(ILogger<JudgeRedStep> logger, IEntityStore entities, RedJudge judge) : ActivityStep(logger, entities)
{
    /// <summary>The activity id the chart's <c>judgeRed</c> state names.</summary>
    public const string Id = "judge-red";

    /// <inheritdoc />
    protected override Task<ActivityResult> Run(ActivityContext ctx, CancellationToken ct) => Task.FromResult(judge.Judge(ctx));
}
