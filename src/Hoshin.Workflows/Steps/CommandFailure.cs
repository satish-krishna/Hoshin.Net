using Hoshin.Workflow.Engine;

namespace Hoshin.Workflows.Steps;

/// <summary>The one bounded text the scaffold, Red and Green judges write into <c>lastError</c> and <c>problems</c> from a command that did not do what the step needs.</summary>
public static class CommandFailure
{
    private const int TailLines = 15;

    /// <summary>
    /// <c>`argv` timed out after Ns</c> when the command timed out, otherwise <c>`argv` headline: tail</c>, the last lines of its output on one line and cut to
    /// 400 characters, as the two-commit split's failure messages are.
    /// </summary>
    public static string Describe(IReadOnlyList<string> argv, AllowListedCommandResult result, TimeSpan timeout, string headline)
    {
        ArgumentNullException.ThrowIfNull(argv);
        ArgumentNullException.ThrowIfNull(result);
        var command = $"`{string.Join(' ', argv)}`";
        return result.TimedOut
            ? $"{command} timed out after {(int)timeout.TotalSeconds}s"
            : $"{command} {headline}: {TaskCommitHelpers.Squash(result.Tail(TailLines))}";
    }
}
