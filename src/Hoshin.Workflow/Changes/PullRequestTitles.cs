using Hoshin.Workflow.Git;
using Hoshin.Workflow.Workspace;

namespace Hoshin.Workflow.Changes;

/// <summary>The one owner of a change's pull request title: the intent's title (or the change name), run through the <c>.hoshin.json</c> naming template the base branch declares.</summary>
public static class PullRequestTitles
{
    /// <summary>
    /// The title for <paramref name="change"/>. <paramref name="intentTitle"/> is the intent's front-matter title, empty when it has none. The naming template is read from the
    /// marker file at the base revision of <paramref name="baseBranch"/> in <paramref name="master"/>; without one the title is returned as is.
    /// </summary>
    public static string Render(IGitBranches branches, IGitQuery query, string master, string? baseBranch, string system, string change, string intentTitle, string type, string scope)
    {
        ArgumentNullException.ThrowIfNull(branches);
        ArgumentNullException.ThrowIfNull(query);
        var title = string.IsNullOrEmpty(intentTitle) ? change : intentTitle;
        var revision = baseBranch is null ? null : branches.BaseRevision(master, baseBranch);
        var marker = revision is null ? null : query.ShowFile(master, revision, MarkerConstants.FileName);
        if (marker is null)
        {
            return title;
        }

        var naming = NamingService.NamingFromText(marker, system, ".hoshin.json on the base branch");
        return !naming.Declared || string.IsNullOrEmpty(naming.Setting?.PullRequestTitle)
            ? title
            : NamingService.RenderNaming(naming.Setting, new NamingValues(type, scope, change, title)).PullRequestTitle ?? title;
    }
}
