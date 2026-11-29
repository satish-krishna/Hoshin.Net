using Hoshin.Workflow.Git;

namespace Hoshin.Workflow.Engine;

/// <summary>What a retry did: the restart it recorded, and the commits since the task's old start that it now builds on.</summary>
public sealed record RetryOutcome(WorkflowRestart Restart, IReadOnlyList<string> Adopted);

/// <summary>
/// Records <see cref="WorkflowRestart"/>s in the ledger of the checkout each task runs in, the same ledger its verdicts and
/// issues go to (<see cref="ITaskRepoResolver"/>). An engineer's retry restarts the one task that used up its attempts;
/// accepting a plan again restarts every unfinished task that has started, from the HEAD after the acceptance.
/// </summary>
public sealed class TaskRestarter(ITaskRepoResolver taskRepos, IGitQuery gitQuery, IGitRunner gitRunner, TimeProvider timeProvider)
{
    public const string RetryReason = "retried by the engineer";

    private readonly ITaskRepoResolver _taskRepos = taskRepos ?? throw new ArgumentNullException(nameof(taskRepos));
    private readonly IGitQuery _gitQuery = gitQuery ?? throw new ArgumentNullException(nameof(gitQuery));
    private readonly IGitRunner _gitRunner = gitRunner ?? throw new ArgumentNullException(nameof(gitRunner));
    private readonly TimeProvider _time = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

    /// <summary>Restarts <paramref name="task"/> from its checkout's HEAD, naming the commits since its old start. Null when HEAD can't be read.</summary>
    public RetryOutcome? Retry(WorkflowRepo master, WorkflowTask task)
    {
        ArgumentNullException.ThrowIfNull(task);
        var target = _taskRepos.Resolve(master, task);
        var oldStart = TaskAttempts.StartHead(target.ReadLedger(), task.Id);
        if (Restart(target, task.Id, RetryReason) is not { } restart)
        {
            return null;
        }

        var adopted = oldStart is null || string.Equals(oldStart, restart.StartHead, StringComparison.Ordinal)
            ? []
            : (_gitRunner.Out(target.Root, ["log", "--format=%h %s", $"{oldStart}..{restart.StartHead}"]) ?? "")
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return new RetryOutcome(restart, adopted);
    }

    /// <summary>Restarts every task of <paramref name="state"/>'s plan that has started and is not done. Returns their ids.</summary>
    public IReadOnlyList<string> RestartUnfinished(WorkflowRepo master, WorkflowState state, string reason)
    {
        ArgumentNullException.ThrowIfNull(state);
        var completed = WorkflowProgress.CompletedTaskIds(state);
        var restarted = new List<string>();
        foreach (var task in state.Plan.Tasks.Where(t => !completed.Contains(t.Id)))
        {
            var target = _taskRepos.Resolve(master, task);
            if (target.ReadLedger().WorkflowIssued.Any(x => x.Task == task.Id) && Restart(target, task.Id, reason) is not null)
            {
                restarted.Add(task.Id);
            }
        }

        return restarted;
    }

    private WorkflowRestart? Restart(WorkflowRepo target, string taskId, string reason)
    {
        var head = _gitQuery.CommitOf(target.Root, "HEAD");
        if (head is null)
        {
            return null;
        }

        WorkflowRestart? written = null;
        target.UpdateLedger(ledger =>
        {
            var fromAttempt = ledger.WorkflowVerdicts.Count(v => v.Task == taskId) + 1;
            written = new WorkflowRestart(taskId, fromAttempt, head, reason, _time.GetUtcNow());
            return ledger with { Restarts = [.. ledger.WorkflowRestarts, written] };
        });
        return written;
    }
}
