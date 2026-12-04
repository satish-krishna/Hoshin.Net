namespace Poc.Steps;

/// <summary>The git operations the judge and request steps need, run in the product repository's own checkout.</summary>
public sealed class Git(string repo)
{
    public const string RunTrailer = "Poc-Run";

    private ProcResult Exec(params string[] args) => Proc.Run("git", ["-C", repo, .. args], repo, TimeSpan.FromMinutes(2));

    private string Must(params string[] args)
    {
        var r = Exec(args);
        if (!r.Ok) throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {r.Tail()}");
        return r.StdOut.Trim();
    }

    public string Head() => Must("rev-parse", "HEAD");

    public string CurrentBranch() => Must("rev-parse", "--abbrev-ref", "HEAD");

    /// <summary>The value of the Poc-Run trailer on HEAD's commit message, if any.</summary>
    public string? HeadRunTrailer()
    {
        var msg = Must("log", "-1", "--format=%B");
        foreach (var line in msg.Split('\n'))
        {
            var t = line.Trim();
            if (t.StartsWith(RunTrailer + ":", StringComparison.Ordinal)) return t[(RunTrailer.Length + 1)..].Trim();
        }
        return null;
    }

    /// <summary>Paths changed in the working tree against HEAD, untracked files included, repository-relative with forward slashes.</summary>
    public IReadOnlyList<string> ChangedPaths()
    {
        // Not Must(): it trims the output, which would eat the first line's leading status column.
        var r = Exec("status", "--porcelain=v1", "-uall", "--no-renames");
        if (!r.Ok) throw new InvalidOperationException($"git status failed: {r.Tail()}");
        return r.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.TrimEnd('\r'))
            .Select(l => l.Length > 3 ? l[3..].Trim().Trim('"') : "")
            .Where(p => p.Length > 0)
            .Select(Norm)
            .Distinct()
            .ToList();
    }

    /// <summary>Makes sure the change's branch is checked out. Switching discards uncommitted agent leftovers; agents never commit, so those are the only uncommitted changes there are.</summary>
    public void EnsureBranch(string branch)
    {
        if (CurrentBranch() == branch) return;
        DiscardWorkingTree();
        Must("checkout", branch);
    }

    /// <summary>Puts the working tree back to HEAD. Ignored files (bin/obj) stay.</summary>
    public void DiscardWorkingTree()
    {
        Must("reset", "--hard", "HEAD");
        Must("clean", "-fd");
    }

    public void CommitAll(string subject, string runKey, bool allowEmpty = false)
    {
        Must("add", "-A");
        var args = new List<string>
        {
            "-c", "user.name=hoshin-poc", "-c", "user.email=hoshin-poc@localhost",
            "commit", "--no-verify", "-q", "-m", subject, "-m", $"{RunTrailer}: {runKey}",
        };
        if (allowEmpty) args.Add("--allow-empty");
        Must([.. args]);
    }

    /// <summary>The blob id of a file at a revision (HEAD by default), or null when it does not exist there.</summary>
    public string? BlobAtHead(string path, string rev = "HEAD")
    {
        var r = Exec("rev-parse", $"{rev}:{path}");
        return r.Ok ? r.StdOut.Trim() : null;
    }

    public string? ShowAtHead(string path, string rev = "HEAD")
    {
        var r = Exec("show", $"{rev}:{path}");
        return r.Ok ? r.StdOut : null;
    }

    public string RevParse(string rev) => Must("rev-parse", rev);

    public static string Norm(string path) => path.Replace('\\', '/').TrimStart('.', '/');
}
