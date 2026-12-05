using Hoshin.Workflows.Activities;

namespace Hoshin.Workflows.Git;

/// <summary>"Git wins": compares the accepted documents' blob ids with the master branch and reports drift.</summary>
public sealed class Reconcile(ChangeGit git)
{
    /// <summary>The event a step raises when an accepted document changed in git.</summary>
    public const string ChangedAfterAccept = "draft.changedAfterAccept";

    private static readonly string[] Documents = ["intent", "spec", "plan"];

    /// <summary>
    /// <see cref="ChangedAfterAccept"/> when any accepted document's blob id differs from its committed blob on the master branch, else null.
    /// A document missing at the ref, or missing from the accepted record, is drift. Before acceptance there is nothing to compare: always null.
    /// Uncommitted edits are not read: git means committed facts.
    /// </summary>
    public string? DriftEvent(ActivityContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var accepted = ctx.Obj("accepted");
        if (accepted is null)
        {
            return null;
        }

        var repo = ctx.Str("masterRepo");
        var branch = ctx.Str("masterBranch");
        var dir = ctx.Str("changeDir").Replace('\\', '/').TrimEnd('/');
        foreach (var doc in Documents)
        {
            var acceptedId = accepted[doc] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
            var committedId = git.BlobAt(repo, branch, $"{dir}/{doc}.md");
            if (acceptedId is null || committedId is null || !string.Equals(acceptedId, committedId, StringComparison.Ordinal))
            {
                return ChangedAfterAccept;
            }
        }

        return null;
    }
}
