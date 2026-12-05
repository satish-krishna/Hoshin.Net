using Hoshin.Workflow.Common;
using Hoshin.Workflow.Documents;
using Hoshin.Workflow.Git;

namespace Hoshin.Workflow.Engine;

/// <summary>
/// Checks a plan that reads without problems against the repositories it names: every task's paths against the base
/// branch of its repository (<see cref="PlanPathRules.BaseProblems"/>) and the classes of its paths against its kind
/// (<see cref="PlanPathRules.KindProblems"/>). Paths are from the repository's root in both layouts. The per-task rule is <see cref="PlanBaseRules"/>'s.
/// </summary>
public sealed class PlanBaseCheck(ITaskRepoResolver taskRepos, IGitBranches gitBranches, IGitQuery gitQuery, IGitStatus gitStatus, IFileSystem fileSystem)
{
    private readonly ITaskRepoResolver _taskRepos = taskRepos ?? throw new ArgumentNullException(nameof(taskRepos));
    private readonly PlanBaseRules _rules = new(gitBranches, gitQuery, gitStatus, fileSystem);

    public List<Problem> Check(WorkflowRepo master, string baseBranch, string planFile, PlanReadResult read)
    {
        ArgumentNullException.ThrowIfNull(master);
        return _rules.Check(master.Root, repoName => _taskRepos.ResolveByName(master, repoName).Root, baseBranch, planFile, read);
    }
}
