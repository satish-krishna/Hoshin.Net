using Hoshin.Workflow.Documents;
using Hoshin.Workflow.Engine;

namespace Hoshin.Workflows.Steps;

/// <summary>Which of a plan task's paths are tests and which are production. The one owner of that split, shared by the run requests and the judges.</summary>
public static class TaskPaths
{
    /// <summary>The task's created and updated paths, with forward slashes.</summary>
    public static IEnumerable<string> Changed(ParsedTask task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return task.Creates.Concat(task.Updates).Select(p => p.Replace('\\', '/'));
    }

    /// <summary>The task's created and updated paths that are test files.</summary>
    public static List<string> TestFiles(ParsedTask task) => [.. Changed(task).Where(p => IsTest(task, p))];

    /// <summary>The task's created and updated paths that are not test files.</summary>
    public static List<string> ProductionFiles(ParsedTask task) => [.. Changed(task).Where(p => !IsTest(task, p))];

    /// <summary>Whether <paramref name="path"/> is a test file for <paramref name="task"/>: it matches the default test patterns or is a test file in the task's test command.</summary>
    public static bool IsTest(ParsedTask task, string path) =>
        TestPathClassifier.IsTestPath(path, WorkflowPlan.DefaultTestPatterns, task.Test is { Length: > 0 } argv ? TestPathClassifier.ExtractTestFilesFromArgv(argv) : null);
}
