using Hoshin.Workflow.Documents;
using Hoshin.Workflows.Activities;
using Hoshin.Workflows.Git;

namespace Hoshin.Workflows.Steps;

/// <summary>Reads the accepted plan's tasks from the master branch by ref, never from the working tree. The one owner of that read.</summary>
public static class AcceptedPlan
{
    /// <summary>The tasks of <c>plan.md</c> at the master branch. A plan that does not parse throws: no step acts on a plan it cannot read.</summary>
    public static List<ParsedTask> Tasks(ChangeGit git, PlanReader planReader, ActivityContext ctx)
    {
        ArgumentNullException.ThrowIfNull(git);
        ArgumentNullException.ThrowIfNull(planReader);
        ArgumentNullException.ThrowIfNull(ctx);
        var dir = ctx.Str("changeDir").Replace('\\', '/').TrimEnd('/');
        var text = git.ReadAt(ctx.Str("masterRepo"), ctx.Str("masterBranch"), $"{dir}/plan.md");
        var read = planReader.Read(text, $"{dir}/plan.md", null, ctx.OptStr("system"));
        return read.Problems.Count > 0
            ? throw new InvalidOperationException($"The accepted plan does not parse: {string.Join("; ", read.Problems.Select(p => p.Message))}")
            : read.Document.Tasks;
    }
}
