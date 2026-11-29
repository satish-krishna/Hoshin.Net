using Hoshin.Workflow.Engine;
using Hoshin.Workflow.Git;

namespace Hoshin.Workflow.Changes;

/// <summary>
/// Abandons the change a session works on (D15): finds its copy and repositories from the change's checkout and discards
/// it through <see cref="ChangeRemoveService"/>. It refuses a session that runs inside the copy, which the abandon removes.
/// </summary>
public sealed class ChangeAbandoner(IWorkspaceLocator workspaces, IGitWorktrees gitWorktrees, ChangeLocator changes, ChangeRemoveService remover)
{
    private readonly IWorkspaceLocator _workspaces = workspaces ?? throw new ArgumentNullException(nameof(workspaces));
    private readonly IGitWorktrees _gitWorktrees = gitWorktrees ?? throw new ArgumentNullException(nameof(gitWorktrees));
    private readonly ChangeLocator _changes = changes ?? throw new ArgumentNullException(nameof(changes));
    private readonly ChangeRemoveService _remover = remover ?? throw new ArgumentNullException(nameof(remover));

    /// <summary>Discards <paramref name="repo"/>'s change. <paramref name="sessionCwd"/> is where the asking session runs, if known.</summary>
    public RemoveOutcome Abandon(WorkflowRepo repo, string? sessionCwd)
    {
        ArgumentNullException.ThrowIfNull(repo);
        var resolution = _workspaces.TryResolve(repo.Root);
        if (resolution?.Master is not { } found || resolution.Workspace is not { } workspace)
        {
            return RemoveOutcome.Refused([$"`{repo.ChangeKey}` is not in a hoshin workspace, so it has no copy to abandon"]);
        }

        var copy = Path.GetFullPath(Path.Combine(ChangeLocator.CopiesFolder(workspace), repo.ChangeKey));
        if (sessionCwd is { Length: > 0 } && IsInside(Path.GetFullPath(sessionCwd), copy))
        {
            return RemoveOutcome.Refused([$"this session runs inside the change's copy ({copy}), which abandon removes. Start a session in {workspace} and abandon from there"]);
        }

        var master = resolution.MasterIsCopy ? _gitWorktrees.MainCheckout(found) : found;
        var repos = _changes.SystemRepos(master, workspace, repo.SystemKey);
        return _remover.Remove(new RemoveInput(master, workspace, repo.SystemKey, repo.ChangeKey, repos, copy, Abandon: true));
    }

    private static bool IsInside(string path, string folder)
    {
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var trimmed = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return path.Equals(trimmed, comparison) || path.StartsWith(trimmed + Path.DirectorySeparatorChar, comparison);
    }
}
