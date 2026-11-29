using Hoshin.Workflow.Documents;
using Hoshin.Workflow.Git;

namespace Hoshin.Workflow.Engine;

/// <summary>What an override did: the passed verdict it recorded and the task's commits, or why it refused (<paramref name="Refusal"/>).</summary>
public sealed record OverrideOutcome(WorkflowVerdict? Verdict, IReadOnlyList<string> Commits, string? Refusal);

/// <summary>
/// Logs a task that failed an attempt as done on the engineer's word, D14's appeal. The task's working-tree changes are
/// committed as they are, the commits made since its start count too, and the reason becomes the build log's departure.
/// Nothing reruns the rule being appealed; <c>task.done</c>, <c>build.finish</c> checks and review still run. Protected files
/// are refused: an override waives a verdict, not a document's acceptance.
/// </summary>
public sealed class TaskOverrider(
    IGitQuery gitQuery,
    IGitStatus gitStatus,
    IGitCommitter gitCommitter,
    IGitRunner gitRunner,
    BuildLogWriter buildLogWriter,
    IWorkflowEventBridge eventBridge,
    ITaskRepoResolver taskRepos,
    TimeProvider timeProvider)
{
    /// <summary>The build log's <c>red</c> for an overridden task.</summary>
    public const string Red = "not observed: overridden by the engineer";

    private const string DeparturePrefix = "overridden by the engineer: ";

    private readonly IGitQuery _gitQuery = gitQuery ?? throw new ArgumentNullException(nameof(gitQuery));
    private readonly IGitStatus _gitStatus = gitStatus ?? throw new ArgumentNullException(nameof(gitStatus));
    private readonly IGitCommitter _gitCommitter = gitCommitter ?? throw new ArgumentNullException(nameof(gitCommitter));
    private readonly IGitRunner _gitRunner = gitRunner ?? throw new ArgumentNullException(nameof(gitRunner));
    private readonly BuildLogWriter _buildLog = buildLogWriter ?? throw new ArgumentNullException(nameof(buildLogWriter));
    private readonly IWorkflowEventBridge _events = eventBridge ?? throw new ArgumentNullException(nameof(eventBridge));
    private readonly ITaskRepoResolver _taskRepos = taskRepos ?? throw new ArgumentNullException(nameof(taskRepos));
    private readonly TimeProvider _time = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

    /// <summary>Commits and logs <paramref name="task"/>'s work with <paramref name="reason"/> as its departure.</summary>
    public OverrideOutcome Override(WorkflowRepo master, WorkflowState state, WorkflowTask task, string reason)
    {
        ArgumentNullException.ThrowIfNull(master);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(task);
        using var runLock = master.AcquireRunLock();
        if (master.ReadLedger().ActiveSubagent is { } active)
        {
            return Refused($"a subagent is working on {active.Task} (attempt {active.Attempt}). Wait for it to finish, then override.");
        }

        var target = _taskRepos.Resolve(master, task);
        var ledger = target.ReadLedger();
        var start = TaskAttempts.StartHead(ledger, task.Id) ?? "";
        var head = _gitQuery.CommitOf(target.Root, "HEAD");
        if (head is null)
        {
            return Refused($"{task.Id} could not be overridden: the HEAD of its checkout can't be read.");
        }

        var changed = ChangedPaths(target, ledger.WorkflowIssued.LastOrDefault(x => x.Task == task.Id));
        var committed = CommitsSince(target.Root, start, head);
        if (WorkRefusal(target, task, start, head, changed, committed) is { } refusal)
        {
            return Refused(refusal);
        }

        if (changed.Length > 0)
        {
            var workType = task.Kind == PlanTaskKind.Docs ? "docs" : string.IsNullOrWhiteSpace(state.Plan.WorkType) ? "feat" : state.Plan.WorkType;
            var commit = _gitCommitter.CommitPaths(target.Root, changed, [$"{workType}({state.Plan.Scope}): {task.Title}", $"Plan-Task: {task.Id}\nGenerated-By: hoshin"]);
            if (!commit.Ok || string.IsNullOrEmpty(commit.Sha))
            {
                _gitCommitter.ResetMixed(target.Root, head);
                return Refused($"{task.Id}'s work could not be committed: {TaskCommitHelpers.Squash(commit.Error ?? commit.Output)}");
            }

            committed = [.. committed, commit.Sha];
            head = commit.Sha;
        }

        return Log(master, target, state, task, reason, head, committed);
    }

    private OverrideOutcome Log(WorkflowRepo master, WorkflowRepo target, WorkflowState state, WorkflowTask task, string reason, string head, IReadOnlyList<string> commits)
    {
        var attempt = target.ReadLedger().WorkflowVerdicts.Count(v => v.Task == task.Id) + 1;
        var verdict = new WorkflowVerdict(task.Id, attempt, head, true, Red, [], _time.GetUtcNow(), TestCommit: null, Departure: DeparturePrefix + reason.Trim());
        var isWorkspace = _events.IsWorkspaceRepo(master);
        if (isWorkspace)
        {
            verdict = TaskLogCommit.Commit(_buildLog, _gitCommitter, master, target, state, task, verdict, commits, Red);
        }

        TaskVerdictRecorder.Record(target, task, verdict, appendSyntheticRun: !isWorkspace);
        if (isWorkspace)
        {
            _events.TryFire(
                master,
                "task.done",
                new Dictionary<string, string>(StringComparer.Ordinal) { ["task"] = task.Id },
                repoOverride: target.RepoKey);
        }

        return new OverrideOutcome(verdict, commits, null);
    }

    private string[] ChangedPaths(WorkflowRepo target, WorkflowIssued? issued) =>
        [.. WorkingTreeSnapshot.FilterTaskChanges(target, WorkingTreeSnapshot.GetChanges(target, _gitStatus), issued?.PreIssuePaths).Select(c => c.Path)];

    private string? WorkRefusal(WorkflowRepo target, WorkflowTask task, string start, string head, string[] changed, List<string> committed)
    {
        var touched = changed.Concat(committed.Count == 0 ? [] : Lines(_gitRunner.Out(target.Root, ["diff", "--name-only", start, head])));
        var protectedHits = touched.Distinct(StringComparer.Ordinal).Where(p => ProtectedPaths.IsProtectedDuringBuild(p, target.Root, target.ChangeFolder)).ToList();
        if (protectedHits.Count > 0)
        {
            return $"{string.Join(", ", protectedHits)} {(protectedHits.Count == 1 ? "is" : "are")} protected during a build: an override logs a task's work, not a document edit. Discard the edit or reopen the document, then override.";
        }

        return changed.Length == 0 && committed.Count == 0
            ? $"{task.Id} has no work to log: nothing changed in the working tree, and nothing was committed since it started at {WorkflowEngine.Short(start)}."
            : null;
    }

    private List<string> CommitsSince(string root, string start, string head) =>
        start.Length == 0 || string.Equals(start, head, StringComparison.Ordinal)
            ? []
            : [.. Lines(_gitRunner.Out(root, ["log", "--reverse", "--format=%H", $"{start}..{head}"]))];

    private static string[] Lines(string? output) =>
        (output ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static OverrideOutcome Refused(string refusal) => new(null, [], refusal);
}
