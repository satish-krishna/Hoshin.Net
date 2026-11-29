using Hoshin.Workflow.Events;

namespace Hoshin.Workflow.Engine;

/// <summary>
/// Pure rules for a task's attempts since its latest <see cref="WorkflowRestart"/>: which failed verdicts count against its
/// budget, and which HEAD its attempts are measured from. Attempt numbers keep rising across restarts, because verdicts
/// and issues are looked up by task and attempt.
/// </summary>
public static class TaskAttempts
{
    public static WorkflowRestart? LatestRestart(IEnumerable<WorkflowRestart> restarts, string taskId) =>
        restarts.LastOrDefault(r => string.Equals(r.Task, taskId, StringComparison.Ordinal));

    /// <summary>The failed verdicts that count against the budget: those since <paramref name="restart"/>, or all of them.</summary>
    public static List<WorkflowVerdict> ChargedFailures(IEnumerable<WorkflowVerdict> verdicts, WorkflowRestart? restart) =>
        verdicts.Where(v => !v.Passed && (restart is null || v.Attempt >= restart.FromAttempt)).ToList();

    /// <summary>The HEAD the task's attempts are measured from: its latest restart's, else its first issue's, else null.</summary>
    public static string? StartHead(RepoLedger ledger, string taskId)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        var restart = LatestRestart(ledger.WorkflowRestarts, taskId);
        if (restart is not null)
        {
            return restart.StartHead;
        }

        var issued = ledger.WorkflowIssued.FirstOrDefault(x => string.Equals(x.Task, taskId, StringComparison.Ordinal));
        return string.IsNullOrEmpty(issued?.StartHead) ? null : issued.StartHead;
    }
}
