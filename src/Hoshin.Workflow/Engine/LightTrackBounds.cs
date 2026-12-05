using Hoshin.Workflow.Common;
using Hoshin.Workflow.Documents;

namespace Hoshin.Workflow.Engine;

/// <summary>The size limits of a light-track change: at most three tasks, all in one repository. One owner for the rule, used by the commit path and the statechart judge.</summary>
public static class LightTrackBounds
{
    /// <summary>The most tasks a light-track plan may hold.</summary>
    public const int MaxTasks = 3;

    /// <summary>Problems with <paramref name="read"/>'s size or repository spread; empty when the plan fits the light track.</summary>
    public static List<Problem> Check(PlanReadResult read, string planFile)
    {
        ArgumentNullException.ThrowIfNull(read);
        var problems = new List<Problem>();
        var tasks = read.Document.Tasks;
        if (tasks.Count > MaxTasks)
        {
            problems.Add(new Problem(planFile, tasks[MaxTasks].Line, "light-track fix allows at most 3 tasks; use the full intent pipeline for larger changes"));
        }

        var distinctRepos = tasks
            .Select(t => t.Repo)
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (distinctRepos.Count > 1)
        {
            problems.Add(new Problem(planFile, 1, $"light-track fix must touch a single repository, found: {string.Join(", ", distinctRepos)}"));
        }

        return problems;
    }
}
