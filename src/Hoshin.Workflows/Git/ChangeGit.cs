using Hoshin.Workflow.Common;
using Hoshin.Workflow.Git;

namespace Hoshin.Workflows.Git;

/// <summary>
/// The git reads and writes the statechart steps make on a change. Every read is by ref and nothing here switches a checkout.
/// Built on the narrow git roles so a step can be tested without a process.
/// </summary>
public sealed class ChangeGit(IGitQuery query, IGitStatus status, IGitBranches branches, IGitCommitter committer)
{
    /// <summary>
    /// The blob id of <paramref name="path"/> (backslashes become slashes, a trailing slash is dropped) at <paramref name="rev"/>, or null when the path is absent at a rev that exists.
    /// An unreadable repository or an unknown rev throws, so a broken read is never mistaken for a missing document.
    /// </summary>
    public string? BlobAt(string repo, string rev, string path) => status.BlobId(repo, rev, path.Replace('\\', '/').TrimEnd('/'));

    /// <summary>
    /// The text of <paramref name="path"/> at <paramref name="rev"/>, read from git and never from the working tree. A path that is not there, or a repository
    /// or rev that cannot be read, throws: a document the caller needs is never silently empty.
    /// </summary>
    public string ReadAt(string repo, string rev, string path)
    {
        var normalized = path.Replace('\\', '/').TrimEnd('/');
        return BlobAt(repo, rev, normalized) is null
            ? throw new CouldNotRunException($"{normalized} is not in {repo} at {rev}")
            : query.ShowFile(repo, rev, normalized) ?? throw new CouldNotRunException($"cannot read {normalized} in {repo} at {rev}");
    }

    /// <summary>The commit at the tip of local <paramref name="branch"/>, or null when the branch does not exist.</summary>
    public string? Tip(string repo, string branch) => query.CommitOf(repo, $"refs/heads/{branch}");

    /// <summary>The paths that differ between two revs.</summary>
    public IReadOnlyList<string> ChangedFiles(string repo, string from, string to) => status.ChangedFilesBetween(repo, from, to, ["."]);

    /// <summary>The paths that differ between where <paramref name="to"/> left <paramref name="baseRef"/> (their merge base) and <paramref name="to"/>.</summary>
    public IReadOnlyList<string> ChangedSinceBase(string repo, string baseRef, string to) =>
        ChangedFiles(repo, branches.MergeBase(repo, baseRef, to) ?? baseRef, to);

    /// <summary>
    /// Every path a run changed since <paramref name="fromRev"/>: the commits after it on HEAD, plus the checkout's uncommitted and untracked files
    /// (listed file by file, never as a folder). Sorted, no duplicates.
    /// </summary>
    public IReadOnlyList<string> ChangesSince(string repo, string fromRev)
    {
        var paths = new HashSet<string>(status.ReportedPaths(repo, ["."]), StringComparer.Ordinal);
        paths.UnionWith(ChangedFiles(repo, fromRev, "HEAD"));
        return [.. paths.Order(StringComparer.Ordinal)];
    }

    /// <summary>The branch the checkout is on, or null when HEAD is detached.</summary>
    public string? CurrentBranch(string repo) => branches.CurrentBranch(repo);

    /// <summary>
    /// Commits <paramref name="paths"/> in <paramref name="repo"/> only when its checkout is on <paramref name="expectedBranch"/>.
    /// Any other branch, or a detached HEAD, is refused with a problem naming both branches; nothing is staged.
    /// </summary>
    public GitCommitOutcome Commit(string repo, string expectedBranch, IReadOnlyList<string> paths, IReadOnlyList<string> paragraphs)
    {
        var current = CurrentBranch(repo);
        if (!string.Equals(current, expectedBranch, StringComparison.Ordinal))
        {
            var error = $"{repo} is on {(current is null ? "a detached HEAD" : $"branch '{current}'")}, not the expected branch '{expectedBranch}'";
            return new GitCommitOutcome(false, null, error, error);
        }

        return committer.CommitPaths(repo, paths, paragraphs);
    }

    /// <summary>
    /// Like <see cref="Commit"/>, but a marker commit: when none of <paramref name="paths"/> has anything left to stage (the run already committed them),
    /// it makes an empty commit with the same message, so the trailers still mark the step.
    /// </summary>
    public GitCommitOutcome CommitMarker(string repo, string expectedBranch, IReadOnlyList<string> paths, IReadOnlyList<string> paragraphs)
    {
        var current = CurrentBranch(repo);
        return string.Equals(current, expectedBranch, StringComparison.Ordinal) && status.ReportedPaths(repo, paths).Count == 0
            ? committer.CommitEmpty(repo, paragraphs)
            : Commit(repo, expectedBranch, paths, paragraphs);
    }

    /// <summary>Creates <paramref name="branch"/> at <paramref name="fromRef"/> when it is missing. Never checks it out; an existing branch is left as it is.</summary>
    public void EnsureBranch(string repo, string branch, string fromRef)
    {
        if (branch.StartsWith('-') || fromRef.StartsWith('-'))
        {
            throw new ArgumentException($"refusing branch '{branch}' from '{fromRef}': a name starting with '-' would be read as a git option");
        }

        if (branches.HasLocalBranch(repo, branch))
        {
            return;
        }

        var created = committer.CreateBranch(repo, branch, fromRef);
        if (!created.Ok && !branches.HasLocalBranch(repo, branch))
        {
            throw new CouldNotRunException($"cannot create branch '{branch}' from '{fromRef}' in {repo}: {(string.IsNullOrEmpty(created.Stderr) ? created.Stdout : created.Stderr).Trim()}");
        }
    }
}
