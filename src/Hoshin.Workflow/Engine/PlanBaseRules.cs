using Hoshin.Workflow.Common;
using Hoshin.Workflow.Documents;
using Hoshin.Workflow.Git;

namespace Hoshin.Workflow.Engine;

/// <summary>
/// The per-task base-branch and path-class checks of a plan, with the test and doc patterns the master repository's <c>.hoshin.json</c> configures.
/// One owner for the rule: <see cref="PlanBaseCheck"/> (ledger-bound, resolves a repository per task) and the statechart judge (one product repository) both call it.
/// </summary>
public sealed class PlanBaseRules(IGitBranches gitBranches, IGitQuery gitQuery, IGitStatus gitStatus, IFileSystem fileSystem)
{
    private readonly IGitBranches _gitBranches = gitBranches ?? throw new ArgumentNullException(nameof(gitBranches));
    private readonly IGitQuery _gitQuery = gitQuery ?? throw new ArgumentNullException(nameof(gitQuery));
    private readonly IGitStatus _gitStatus = gitStatus ?? throw new ArgumentNullException(nameof(gitStatus));
    private readonly IFileSystem _fs = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));

    /// <summary>Checks every task of <paramref name="read"/> against <paramref name="baseBranch"/> of the repository <paramref name="repoRootOf"/> names for it.</summary>
    public List<Problem> Check(string masterRoot, Func<string, string> repoRootOf, string baseBranch, string planFile, PlanReadResult read)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(masterRoot);
        ArgumentNullException.ThrowIfNull(repoRootOf);
        ArgumentNullException.ThrowIfNull(read);

        var settings = MarkerBuildSettings.Read(masterRoot, _fs);
        var testPatterns = settings.TestPatterns is { Length: > 0 } t ? t : WorkflowPlan.DefaultTestPatterns;
        var docPatterns = settings.DocPatterns is { Length: > 0 } d ? d : PlanPathRules.DefaultDocPatterns;

        var problems = new List<Problem>();
        var bases = new Dictionary<string, (string Root, string? Revision)>(StringComparer.Ordinal);
        foreach (var task in read.Document.Tasks)
        {
            var messages = PlanPathRules.KindProblems(task, testPatterns, docPatterns);
            if (!bases.TryGetValue(task.Repo, out var repoBase))
            {
                var root = repoRootOf(task.Repo);
                repoBase = (root, _gitBranches.BaseRevision(root, baseBranch));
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
}
