namespace Hoshin.Workflow.Documents;

/// <summary>
/// The plan grammar's rules for one task that hold in any repository: its kind against its <c>test</c> command, and the
/// paths it creates, updates and deletes. Rules that need the repository (test and doc patterns, the base branch) are
/// checked elsewhere.
/// </summary>
public static class PlanTaskRules
{
    public static IEnumerable<string> Problems(ParsedTask task)
    {
        if (task.Kind is { } kind)
        {
            if (kind.HasTest() && task.Test is null)
            {
                yield return $"task {task.Id} is {kind.ToWire()} but has no test command";
            }
            else if (!kind.HasTest() && task.Test is not null)
            {
                yield return $"task {task.Id} is {kind.ToWire()}, so it has no test command";
            }

            if (!kind.HasTest() && task.Compile is not null)
            {
                yield return $"task {task.Id} is {kind.ToWire()}, so it has no compile command";
            }
        }

        var paths = task.Creates.Concat(task.Updates).Concat(task.Deletes).ToList();
        if (paths.Count == 0)
        {
            yield return $"task {task.Id} names no path: list what it creates, updates or deletes";
        }

        foreach (var path in paths.Where(p => !IsRelativeFilePath(p)).Distinct(StringComparer.Ordinal))
        {
            yield return $"task {task.Id} path `{path}` is not a relative file path from the repository root";
        }

        foreach (var path in paths.GroupBy(p => p, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key))
        {
            yield return $"task {task.Id} lists `{path}` more than once";
        }
    }

    /// <summary>A path from the repository root: <c>/</c>-separated, not absolute, no <c>.</c> or <c>..</c> segment, not a folder.</summary>
    public static bool IsRelativeFilePath(string path) =>
        path.Length > 0
        && !path.Contains('\\', StringComparison.Ordinal)
        && !path.StartsWith('/')
        && !path.EndsWith('/')
        && !(path.Length > 1 && path[1] == ':')
        && path.Split('/').All(segment => segment.Length > 0 && segment != "." && segment != "..");
}
