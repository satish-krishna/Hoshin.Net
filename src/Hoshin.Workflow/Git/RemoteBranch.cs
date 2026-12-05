namespace Hoshin.Workflow.Git;

/// <summary>What a repository's remote holds for a branch: its tip (null when the branch is not there) and the reason a push would be refused, if any.</summary>
public sealed record RemoteBranchState(string? Head, string? Problem);

/// <summary>The one owner of the checks made against a remote before a branch is pushed: it has an origin, it can be reached, and any branch of that name on it is this machine's work.</summary>
public static class RemoteBranch
{
    /// <summary>
    /// Asks <c>origin</c> of <paramref name="path"/> about <paramref name="branch"/>. The problem is set when there is no origin, it cannot be reached, or the
    /// remote branch holds work that is not an ancestor of <paramref name="head"/> (the local tip). The head is set whenever the remote has the branch.
    /// </summary>
    public static RemoteBranchState Inspect(IGitRunner runner, IGitQuery query, IGitBranches branches, string repo, string path, string branch, string head)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(branches);
        var url = runner.Out(path, ["remote", "get-url", "origin"]);
        if (string.IsNullOrEmpty(url))
        {
            return new RemoteBranchState(null, $"{repo} has no remote named origin to push to");
        }

        var listed = runner.Run(path, ["ls-remote", "--heads", "origin", $"refs/heads/{branch}"]);
        if (!listed.Ok)
        {
            return new RemoteBranchState(null, $"{repo}'s remote cannot be reached: {listed.Stderr.Trim()}");
        }

        var remoteHead = listed.Stdout.Trim().Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (string.IsNullOrEmpty(remoteHead))
        {
            return new RemoteBranchState(null, null);
        }

        return query.CommitOf(path, remoteHead) is not null && branches.IsAncestor(path, remoteHead, head)
            ? new RemoteBranchState(remoteHead, null)
            : new RemoteBranchState(remoteHead, $"{branch} is already taken on {repo}'s remote by work that is not on this machine's branch: pick a new name with change rename, and nothing is pushed");
    }
}
