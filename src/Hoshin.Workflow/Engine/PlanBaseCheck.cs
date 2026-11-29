using Hoshin.Workflow.Common;
using Hoshin.Workflow.Documents;
using Hoshin.Workflow.Git;

namespace Hoshin.Workflow.Engine;

/// <summary>
/// Checks a plan that reads without problems against the repositories it names: every task's paths against the base
/// branch of its repository (<see cref="PlanPathRules.BaseProblems"/>) and the classes of its paths against its kind
/// (<see cref="PlanPathRules.KindProblems"/>). Paths are from the repository's root in both layouts.
/// </summary>
public sealed class PlanBaseCheck(ITaskRepoResolver taskRepos, IGitBranches gitBranches, IGitQuery gitQuery, IGitStatus gitStatus, IFileSystem fileSystem)
{
    private readonly ITaskRepoResolver _taskRepos = taskRepos ?? throw new ArgumentNullException(nameof(taskRepos));
    private readonly IGitBranches _gitBranches = gitBranches ?? throw new ArgumentNullException(nameof(gitBranches));
    private readonly IGitQuery _gitQuery = gitQuery ?? throw new ArgumentNullException(nameof(gitQuery));
    private readonly IGitStatus _gitStatus = gitStatus ?? throw new ArgumentNullException(nameof(gitStatus));
    private readonly IFileSystem _fs = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));

    public List<Problem> Check(WorkflowRepo master, string baseBranch, string planFile, PlanReadResult read)
    {
        ArgumentNullException.ThrowIfNull(master);
        ArgumentNullException.ThrowIfNull(read);

        var settings = MarkerBuildSettings.Read(master.Root, _fs);
        var testPatterns = settings.TestPatterns is { Length: > 0 } t ? t : WorkflowPlan.DefaultTestPatterns;
        var docPatterns = settings.DocPatterns is { Length: > 0 } d ? d : PlanPathRules.DefaultDocPatterns;

        var problems = new List<Problem>();
        var bases = new Dictionary<string, (string Root, string? Revision)>(StringComparer.Ordinal);
        foreach (var task in read.Document.Tasks)
        {
            var messages = PlanPathRules.KindProblems(task, testPatterns, docPatterns);
            if (!bases.TryGetValue(task.Repo, out var repoBase))
            {
                repoBase = BaseOf(master, task.Repo, baseBranch);
                bases[task.Repo] = repoBase;
            }

            if (repoBase.Revision is null)
            {
                messages.Add($"task {task.Id}: the base branch {baseBranch} of {task.Repo} can't be read, so its paths can't be checked: fetch it");
            }
            else
            {
                var (root, revision) = (repoBase.Root, repoBase.Revision);
                messages.AddRange(PlanPathRules.BaseProblems(task, baseBranch, p => _gitQuery.ExistsAt(root, revision, p), p => _gitStatus.IsIgnored(root, p)));
            }

            problems.AddRange(messages.Select(m => new Problem(planFile, task.Line, m)));
        }

        return problems;
    }

    /// <summary>The checkout the build will run the task in, from the same resolver, and its base revision.</summary>
    private (string Root, string? Revision) BaseOf(WorkflowRepo master, string repoName, string baseBranch)
    {
        var root = _taskRepos.ResolveByName(master, repoName).Root;
        return (root, _gitBranches.BaseRevision(root, baseBranch));
    }
}
