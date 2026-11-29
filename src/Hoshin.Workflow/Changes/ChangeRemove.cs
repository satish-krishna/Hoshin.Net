using System.Text.Json;
using Hoshin.Workflow.Engine;
using Hoshin.Workflow.Git;
using Hoshin.Workflow.Workspace;

namespace Hoshin.Workflow.Changes;

public sealed record RemoveInput(string Master, string Workspace, string System, string Change, IReadOnlyList<string> Repos, string Copy, bool Abandon = false);

/// <summary>A deleted branch's last commit: <c>git -C &lt;Path&gt; branch &lt;Branch&gt; &lt;Tip&gt;</c> brings it back.</summary>
public sealed record BranchTip(string Repo, string Path, string Branch, string Tip);

/// <summary>
/// What a removal did. An abandon also says how to recover: each deleted branch's tip (<paramref name="Recovery"/>) and the
/// copy's uncommitted files it discarded (<paramref name="Discarded"/>), which nothing brings back.
/// </summary>
public sealed record RemoveOutcome(List<string> Problems, List<string> Removed, List<string> Kept, List<BranchTip> Recovery, List<string> Discarded)
{
    public static RemoveOutcome Refused(List<string> problems) => new(problems, [], [], [], []);
}

/// <summary>
/// Removes a change's worktree copy and its merged local branches. An abandon (D15) discards the change instead: it
/// force-removes the copy with its uncommitted files, force-deletes the change branches whatever they hold, and clears
/// hoshin's state for the change (its ledgers, and the step and run when they are the change's). It still refuses a change
/// with a pull request, and a product repository that has the change branch checked out.
/// </summary>
public sealed class ChangeRemoveService(IGitClient git, AppService apps, ChangeRecordStore changeRecords)
{
    public const string ClearedState = "hoshin state";

    private static readonly string[] StateFiles = ["step.json", "run.json"];

    private readonly IGitClient _git = git ?? throw new ArgumentNullException(nameof(git));
    private readonly AppService _apps = apps ?? throw new ArgumentNullException(nameof(apps));
    private readonly ChangeRecordStore _changeRecords = changeRecords ?? throw new ArgumentNullException(nameof(changeRecords));

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Maintainability", "CA1502:Avoid excessive complexity", Justification = "baselined: existing method")]
    public RemoveOutcome Remove(RemoveInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var record = _changeRecords.Read(Path.Combine(input.Copy, "intent", input.System, input.Change));
        if (!Directory.Exists(input.Copy) || record is null)
        {
            return RemoveOutcome.Refused([$"{input.Change} has no copy with a {ChangeRecordStore.RecordFileName} at {input.Copy}"]);
        }

        var main = _git.MainCheckout(input.Copy);
        var products = _apps.ProductRepositories(input.Master, input.Workspace, input.Repos);
        var isRejected = input.Abandon && IsRejected(input);
        if (input.Abandon && AbandonRefusals(record, products) is { Count: > 0 } refusals)
        {
            return RemoveOutcome.Refused(refusals);
        }

        var discarded = input.Abandon ? _git.DirtyPaths(input.Copy) : [];
        var gone = _git.Run(main, input.Abandon ? ["worktree", "remove", "--force", input.Copy] : ["worktree", "remove", input.Copy]);
        if (!gone.Ok)
        {
            var dirty = Directory.Exists(input.Copy) ? _git.DirtyPaths(input.Copy) : [];
            var msg = dirty.Count > 0 && !input.Abandon
                ? $"the change's copy has uncommitted files: {string.Join(", ", dirty)}"
                : $"git could not remove the copy: {gone.Stderr.Trim()}";
            return RemoveOutcome.Refused([msg]);
        }

        var removed = new List<string> { "copy" };
        var kept = new List<string>();
        var recovery = new List<BranchTip>();
        var targets = new List<(string Repo, string Path)> { ("master", main) };
        targets.AddRange(products.Select(r => (r.Repo, r.Path)));

        foreach (var (repo, path) in targets)
        {
            if (!Directory.Exists(path) || !_git.HasLocalBranch(path, record.Branch))
            {
                continue;
            }

            if (repo == "master" && isRejected)
            {
                kept.Add($"master: {record.Branch} (it records the rejected intent)");
                continue;
            }

            var tip = _git.Out(path, ["rev-parse", "--verify", "--quiet", $"refs/heads/{record.Branch}"])?.Trim();
            var r = _git.Run(path, ["branch", "--quiet", input.Abandon ? "-D" : "-d", record.Branch]);
            if (r.Ok)
            {
                removed.Add($"{repo}: {record.Branch}");
                if (input.Abandon && !string.IsNullOrEmpty(tip))
                {
                    recovery.Add(new BranchTip(repo, Path.GetFullPath(path), record.Branch, tip));
                }
            }
            else
            {
                var firstLine = r.Stderr.Trim().Replace("\r\n", "\n").Split('\n')[0];
                kept.Add($"{repo}: {record.Branch} ({firstLine})");
            }
        }

        if (input.Abandon && ClearState(input, targets.Select(t => t.Path)))
        {
            removed.Add(ClearedState);
        }

        return new RemoveOutcome([], removed, kept, recovery, discarded);
    }

    private bool IsRejected(RemoveInput input)
    {
        var path = $"intent/{input.System}/{input.Change}/intent.md";
        var text = _git.ShowFile(input.Copy, "HEAD", path);
        return text is not null && FixStateService.StatusOf(text, path) == "rejected";
    }

    private List<string> AbandonRefusals(ChangeRecord record, IEnumerable<RepositoryRef> products)
    {
        var problems = new List<string>();
        foreach (var pr in record.PullRequests)
        {
            problems.Add($"{ChangeRecordStore.RecordFileName} records a pull request: {pr.Url}; a change with a pull request is not abandoned, close the pull request and remove the change once it is done");
        }

        foreach (var r in products)
        {
            if (_git.HasLocalBranch(r.Path, record.Branch) && _git.CheckedOutIn(r.Path, record.Branch) is { } where)
            {
                var baseBranch = _git.BaseBranch(r.Path);
                problems.Add($"{r.Repo} has {record.Branch} checked out in {where}; switch it to {baseBranch ?? "its base branch"} first");
            }
        }

        return problems;
    }

    /// <summary>Deletes the change's ledgers, and the step and run files of every checkout's state when they are the change's.</summary>
    private bool ClearState(RemoveInput input, IEnumerable<string> checkouts)
    {
        var cleared = false;
        foreach (var hoshinDir in checkouts.Select(HoshinDirOf).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var ledger = ChangeLedgerPaths.LedgerFolder(hoshinDir, input.System, input.Change);
            if (Directory.Exists(ledger))
            {
                Directory.Delete(ledger, recursive: true);
                cleared = true;
            }

            foreach (var file in StateFiles.Select(f => Path.Combine(hoshinDir, f)))
            {
                if (File.Exists(file) && IsTheChanges(file, input))
                {
                    File.Delete(file);
                    cleared = true;
                }
            }
        }

        return cleared;
    }

    private string? HoshinDirOf(string checkout)
    {
        var common = Directory.Exists(checkout) ? _git.GitDirs(checkout)?.Common : null;
        return common is null ? null : Path.Combine(Path.GetFullPath(Path.Combine(checkout, common)), "hoshin");
    }

    private static bool IsTheChanges(string stateFile, RemoveInput input)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(stateFile));
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("changeFolder", out var folder)
                || folder.GetString() is not { Length: > 0 } changeFolder)
            {
                return false;
            }

            var normalized = changeFolder.Replace('\\', '/').TrimEnd('/');
            return normalized.EndsWith($"/intent/{input.System}/{input.Change}", StringComparison.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
