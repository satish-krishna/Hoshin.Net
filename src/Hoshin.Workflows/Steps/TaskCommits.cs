using Hoshin.Workflow.Git;

namespace Hoshin.Workflows.Steps;

/// <summary>
/// The commits that mark a task's steps on the change branch, and the read every judge uses to stay idempotent: a step is done when a commit
/// between the base and the branch carries that task's <c>Hoshin-Task</c> trailer and that step's <c>Hoshin-Step</c> trailer.
/// </summary>
public sealed class TaskCommits(IGitQuery query)
{
    /// <summary>The trailer that names the plan task a commit belongs to.</summary>
    public const string TaskTrailer = "Hoshin-Task";

    /// <summary>The trailer that names the step of the task a commit completes.</summary>
    public const string StepTrailer = "Hoshin-Step";

    /// <summary>The step value of the stubs commit.</summary>
    public const string Stubs = "stubs";

    /// <summary>The step value of the failing-tests commit.</summary>
    public const string Test = "test";

    /// <summary>The step value of the implementation commit.</summary>
    public const string Work = "work";

    /// <summary>The subject of a task's stubs commit.</summary>
    public static string StubsSubject(string taskId) => $"chore({taskId}): add stubs";

    /// <summary>The subject of a task's failing-tests commit.</summary>
    public static string TestSubject(string taskId) => $"test({taskId}): add failing tests";

    /// <summary>The commit message paragraphs for <paramref name="subject"/>: the subject, then the trailer block for the task and step.</summary>
    public static IReadOnlyList<string> Paragraphs(string subject, string taskId, string step) =>
        [subject, $"{TaskTrailer}: {taskId}\n{StepTrailer}: {step}\nGenerated-By: hoshin"];

    /// <summary>Whether a commit in <c>baseRef..branch</c> of <paramref name="repo"/> carries both trailers for <paramref name="taskId"/> and <paramref name="step"/>.</summary>
    public bool Has(string repo, string branch, string baseRef, string taskId, string step)
    {
        var ofTask = query.CommitsWithTrailer(repo, baseRef, branch, TaskTrailer)
            .Where(c => c.Values.Contains(taskId, StringComparer.Ordinal))
            .Select(c => c.Sha)
            .ToHashSet(StringComparer.Ordinal);
        return ofTask.Count > 0
            && query.CommitsWithTrailer(repo, baseRef, branch, StepTrailer)
                .Any(c => ofTask.Contains(c.Sha) && c.Values.Contains(step, StringComparer.Ordinal));
    }
}
