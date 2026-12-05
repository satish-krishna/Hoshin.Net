using Hoshin.Workflow.Changes;
using Hoshin.Workflow.Documents;
using Hoshin.Workflow.Git;
using Hoshin.Workflows.Git;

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

    /// <summary>
    /// The commit type of a task's implementation commit: the change branch's own prefix (branches are <c>&lt;type&gt;/&lt;kebab&gt;</c>), as the two-commit split took it from the change record,
    /// and <c>feat</c> when the branch carries none of the allowed types.
    /// </summary>
    public static string WorkType(string branch)
    {
        ArgumentNullException.ThrowIfNull(branch);
        var slash = branch.IndexOf('/', StringComparison.Ordinal);
        var type = slash > 0 ? branch[..slash] : null;
        return type is not null && ChangeRecordStore.CommitTypes.Contains(type) ? type : "feat";
    }

    /// <summary>The subject of a task's implementation commit: <c>&lt;type&gt;(&lt;task&gt;): &lt;title&gt;</c>.</summary>
    public static string WorkSubject(string branch, string taskId, string title) => $"{WorkType(branch)}({taskId}): {title}";

    /// <summary>The commit message paragraphs for <paramref name="subject"/>: the subject, then the trailer block for the task and step.</summary>
    public static IReadOnlyList<string> Paragraphs(string subject, string taskId, string step) =>
        [subject, $"{TaskTrailer}: {taskId}\n{StepTrailer}: {step}\nGenerated-By: hoshin"];

    /// <summary>Whether a commit in <c>baseRef..branch</c> of <paramref name="repo"/> carries both trailers for <paramref name="taskId"/> and <paramref name="step"/>.</summary>
    public bool Has(string repo, string branch, string baseRef, string taskId, string step) =>
        Find(repo, branch, baseRef, taskId, step) is not null;

    /// <summary>
    /// Where the change stands, read from git: the index of the first plan task without a <c>Hoshin-Step: work</c> commit on <c>baseRef..branch</c>,
    /// or <c>tasks.Count</c> when every task has one. The one owner of that read; the entity's <c>taskIndex</c> follows it, never the other way round.
    /// </summary>
    public int FirstUnfinished(string repo, string branch, string baseRef, IReadOnlyList<ParsedTask> tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        var index = 0;
        while (index < tasks.Count && Has(repo, branch, baseRef, tasks[index].Id, Work))
        {
            index++;
        }

        return index;
    }

    /// <summary>
    /// The test files the implement step may not change, read from git: for the task at <paramref name="index"/> and every earlier plan task that has a
    /// <c>Hoshin-Step: test</c> commit on <c>baseRef..branch</c>, the files changed from the merge base to that commit that are tests by that task's own test rule.
    /// The one owner of the set, used for the implement run's deny list and by the Green judge. A task without a test commit contributes nothing.
    /// </summary>
    public HashSet<string> FixedTests(ChangeGit git, string repo, string branch, string baseRef, IReadOnlyList<ParsedTask> tasks, int index)
    {
        ArgumentNullException.ThrowIfNull(git);
        ArgumentNullException.ThrowIfNull(tasks);
        var locked = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i <= index && i < tasks.Count; i++)
        {
            var task = tasks[i];
            if (Find(repo, branch, baseRef, task.Id, Test) is { } sha)
            {
                locked.UnionWith(git.ChangedSinceBase(repo, baseRef, sha).Where(p => TaskPaths.IsTest(task, p)));
            }
        }

        return locked;
    }

    /// <summary>The commit in <c>baseRef..branch</c> of <paramref name="repo"/> that carries both trailers for <paramref name="taskId"/> and <paramref name="step"/>, or null.</summary>
    public string? Find(string repo, string branch, string baseRef, string taskId, string step)
    {
        var ofTask = query.CommitsWithTrailer(repo, baseRef, branch, TaskTrailer)
            .Where(c => c.Values.Contains(taskId, StringComparer.Ordinal))
            .Select(c => c.Sha)
            .ToHashSet(StringComparer.Ordinal);
        return ofTask.Count == 0
            ? null
            : query.CommitsWithTrailer(repo, baseRef, branch, StepTrailer)
                .FirstOrDefault(c => ofTask.Contains(c.Sha) && c.Values.Contains(step, StringComparer.Ordinal))?.Sha;
    }
}
