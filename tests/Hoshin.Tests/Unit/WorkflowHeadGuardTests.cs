using Hoshin.Workflow.Engine;
using Hoshin.Workflow.Events;
using Xunit;

namespace Hoshin.Tests.Unit;

/// <summary>
/// F7 / REAL-RUN-1: the head guard measured HEAD from a task's first issue, so hoshin's own reopen and accept commits
/// read as "HEAD moved outside the workflow". It now measures from the task's latest restart.
/// </summary>
public sealed class WorkflowHeadGuardTests
{
    private static readonly DateTimeOffset At = DateTimeOffset.UnixEpoch;

    private static RepoLedger Issued(params WorkflowRestart[] restarts) => LedgerStore.Empty() with
    {
        Issued = [new WorkflowIssued("T1", 1, "start", At)],
        Verdicts = [new WorkflowVerdict("T1", 1, "start", false, "not observed", ["fail"], At), new WorkflowVerdict("T0", 1, "done-t0", true, "observed", [], At)],
        Restarts = restarts.Length == 0 ? null : [.. restarts],
    };

    [Theory]
    [InlineData("start", false)]
    [InlineData("done-t0", false)]
    [InlineData("accepted-again", true)]
    public void WithoutARestart_HeadIsMeasuredFromTheFirstIssue(string head, bool moved) =>
        Assert.Equal(moved, WorkflowHeadGuard.HasUnexpectedHeadMove(Issued(), "T1", head));

    [Theory]
    [InlineData("accepted-again", false)]
    [InlineData("start", true)]
    [InlineData("hand-commit", true)]
    public void AfterARestart_HeadIsMeasuredFromTheRestart(string head, bool moved) =>
        Assert.Equal(moved, WorkflowHeadGuard.HasUnexpectedHeadMove(Issued(new WorkflowRestart("T1", 2, "accepted-again", "the plan was accepted again", At)), "T1", head));

    [Fact]
    public void ATaskNeverIssued_HasNoStartToMoveFrom() =>
        Assert.False(WorkflowHeadGuard.HasUnexpectedHeadMove(LedgerStore.Empty(), "T1", "anything"));

    [Fact]
    public void TheLatestRestartWins_AndOnlyFailuresSinceItAreCharged()
    {
        var first = new WorkflowRestart("T1", 2, "a", "retried by the engineer", At);
        var second = new WorkflowRestart("T1", 4, "b", "retried by the engineer", At);
        var ledger = Issued(first, new WorkflowRestart("T2", 9, "x", "other task", At), second);

        Assert.Equal("b", TaskAttempts.StartHead(ledger, "T1"));
        Assert.Same(second, TaskAttempts.LatestRestart(ledger.WorkflowRestarts, "T1"));
        var verdicts = Enumerable.Range(1, 5).Select(i => new WorkflowVerdict("T1", i, "h", i == 5, "r", [], At)).ToList();
        Assert.Equal([4], TaskAttempts.ChargedFailures(verdicts, second).Select(v => v.Attempt));
        Assert.Equal([1, 2, 3, 4], TaskAttempts.ChargedFailures(verdicts, null).Select(v => v.Attempt));
    }
}
