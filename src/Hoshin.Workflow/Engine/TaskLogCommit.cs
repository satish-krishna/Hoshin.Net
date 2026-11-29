using Hoshin.Workflow.Git;

namespace Hoshin.Workflow.Engine;

/// <summary>Writes a passed task's build log entry in the master's change folder and commits it.</summary>
internal static class TaskLogCommit
{
    /// <summary>
    /// Appends <paramref name="task"/>'s entry (with the verdict's departure, if any) and commits it. When the master is the
    /// task's own checkout, the returned verdict's head is the log commit, so the head guard reads it as the workflow's.
    /// </summary>
    public static WorkflowVerdict Commit(
        BuildLogWriter buildLog,
        IGitCommitter committer,
        WorkflowRepo masterRepo,
        WorkflowRepo targetRepo,
        WorkflowState state,
        WorkflowTask task,
        WorkflowVerdict verdict,
        IReadOnlyList<string> commits,
        string red)
    {
        var logPath = buildLog.AppendEntry(masterRepo.ChangeFolder, targetRepo.RepoKey, task.Id, commits, red, verdict.Departure);
        var logRel = Path.GetRelativePath(masterRepo.Root, logPath).Replace('\\', '/');
        var logCommit = committer.CommitPaths(
            masterRepo.Root,
            [logRel],
            [$"docs({state.Plan.Scope}): log {task.Id} {state.Plan.Change}", "Generated-By: hoshin"]);
        var sameRepo = string.Equals(masterRepo.Root, targetRepo.Root, StringComparison.OrdinalIgnoreCase);
        return sameRepo && logCommit.Ok && !string.IsNullOrEmpty(logCommit.Sha)
            ? verdict with { Head = logCommit.Sha }
            : verdict;
    }
}
