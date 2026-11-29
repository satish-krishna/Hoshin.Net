using Hoshin.Workflow.Events;

namespace Hoshin.Workflow.Engine;

/// <summary>
/// Authoritative library-side enforcement that git <c>HEAD</c> has not moved via commits outside the workflow (T04 / S3).
/// The PreToolUse shell regex guard is a speed bump; this check is the real enforcement. HEAD is measured from the
/// task's latest restart (<see cref="TaskAttempts.StartHead"/>), so hoshin's own commits before a restart are not moves.
/// </summary>
public static class WorkflowHeadGuard
{
    public const string UnexpectedHeadMoveReason = "git: HEAD moved outside the workflow";

    public static bool HasUnexpectedHeadMove(RepoLedger ledger, string taskId, string currentHead)
    {
        var start = TaskAttempts.StartHead(ledger, taskId);
        if (start is null || string.Equals(currentHead, start, StringComparison.Ordinal))
        {
            return false;
        }

        return !ledger.WorkflowVerdicts.Any(v => v.Passed && string.Equals(v.Head, currentHead, StringComparison.Ordinal));
    }
}
