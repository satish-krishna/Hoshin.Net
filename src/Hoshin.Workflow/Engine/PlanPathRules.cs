using Hoshin.Workflow.Documents;

namespace Hoshin.Workflow.Engine;

/// <summary>What a path in a plan task is, for checking it against the task's kind.</summary>
public enum PlanPathClass
{
    Test,
    Doc,
    Other,
}

/// <summary>
/// D14 checks of a plan task's paths that need more than the plan's text: the paths against the base branch of the task's
/// repository, and the class of each path (test, doc or other) against the task's kind. Every rule is mechanical; a plan
/// that breaks one is refused back to its author before it can cost an attempt.
/// </summary>
public static class PlanPathRules
{
    /// <summary>The doc patterns used when <c>.hoshin.json</c> sets no <c>docPatterns</c>.</summary>
    public static readonly string[] DefaultDocPatterns = ["**/*.md", "docs/**"];

    /// <summary>
    /// Problems with <paramref name="task"/>'s paths against the base branch <paramref name="baseName"/>, where
    /// <paramref name="existsOnBase"/> says whether a root-relative path (a file or a folder) is there. A command argument
    /// that <paramref name="ignored"/> says git ignores (an installed tool, build output) is not the plan's to check.
    /// </summary>
    public static List<string> BaseProblems(ParsedTask task, string baseName, Func<string, bool> existsOnBase, Func<string, bool> ignored)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(existsOnBase);
        ArgumentNullException.ThrowIfNull(ignored);

        var problems = new List<string>();
        problems.AddRange(task.Creates.Where(existsOnBase)
            .Select(p => $"task {task.Id} creates `{p}`, which is already on the base branch {baseName}: list it in updates"));
        problems.AddRange(task.Updates.Where(p => !existsOnBase(p))
            .Select(p => $"task {task.Id} updates `{p}`, which is not on the base branch {baseName}: list a new file in creates, with its path from the repository's root"));
        problems.AddRange(task.Deletes.Where(p => !existsOnBase(p))
            .Select(p => $"task {task.Id} deletes `{p}`, which is not on the base branch {baseName}"));
        problems.AddRange(CommandProblems(task, "test", task.Test, baseName, p => existsOnBase(p) || ignored(p)));
        problems.AddRange(CommandProblems(task, "compile", task.Compile, baseName, p => existsOnBase(p) || ignored(p)));
        return problems;
    }

    /// <summary>Problems with the classes of <paramref name="task"/>'s paths for its kind.</summary>
    public static List<string> KindProblems(ParsedTask task, IReadOnlyList<string> testPatterns, IReadOnlyList<string> docPatterns)
    {
        ArgumentNullException.ThrowIfNull(task);
        if (task.Kind is not { } kind)
        {
            return [];
        }

        var classes = task.Creates.Concat(task.Updates).Concat(task.Deletes)
            .Select(p => (Path: p, Class: Classify(p, testPatterns, docPatterns)))
            .ToList();
        var wire = kind.ToWire();
        var tests = $"testPatterns: {string.Join(", ", testPatterns)}";
        var docs = $"docPatterns: {string.Join(", ", docPatterns)}";
        bool Any(PlanPathClass c) => classes.Exists(x => x.Class == c);
        IEnumerable<string> Each(PlanPathClass c, string why) =>
            classes.Where(x => x.Class == c).Select(x => $"task {task.Id} is {wire}, but `{x.Path}` {why}");

        return kind switch
        {
            PlanTaskKind.RedGreen => [
                .. Any(PlanPathClass.Test) ? [] : new[] { $"task {task.Id} is red-green but lists no test path ({tests}): list the test it changes, or make it no-test" },
                .. Any(PlanPathClass.Other) ? [] : new[] { $"task {task.Id} is red-green but lists only tests and docs: a task that changes only tests is test-only" },
            ],
            PlanTaskKind.TestOnly => [
                .. Each(PlanPathClass.Other, $"is not a test or a doc path ({tests}; {docs}): split the production change into its own task"),
                .. Any(PlanPathClass.Test) ? [] : new[] { $"task {task.Id} is test-only but lists no test path ({tests})" },
            ],
            PlanTaskKind.NoTest => [
                .. Each(PlanPathClass.Test, "is a test path: a task that changes a test is red-green or test-only"),
                .. Any(PlanPathClass.Other) || Any(PlanPathClass.Test) ? [] : new[] { $"task {task.Id} is no-test but lists only docs: a task that changes only docs is docs" },
            ],
            PlanTaskKind.Docs => [.. Each(PlanPathClass.Test, "is a test path, not a doc path"), .. Each(PlanPathClass.Other, $"is not a doc path ({docs})")],
            _ => [],
        };
    }

    /// <summary>Test first, then doc, then other: a test written in markdown is a test.</summary>
    public static PlanPathClass Classify(string path, IReadOnlyList<string> testPatterns, IReadOnlyList<string> docPatterns)
    {
        ArgumentNullException.ThrowIfNull(docPatterns);
        if (TestPathClassifier.IsTestPath(path, testPatterns))
        {
            return PlanPathClass.Test;
        }

        return docPatterns.Any(p => TestPathClassifier.MatchesGlob(path, p)) ? PlanPathClass.Doc : PlanPathClass.Other;
    }

    /// <summary>
    /// The arguments of <paramref name="argv"/> that name a path: past the program, not an option, holding a <c>/</c>,
    /// and with no <c>=</c>, <c>~</c>, wildcard or URL scheme (a filter expression is not a path).
    /// </summary>
    public static IEnumerable<string> PathArguments(string[] argv)
    {
        ArgumentNullException.ThrowIfNull(argv);
        foreach (var arg in argv.Skip(1))
        {
            if (arg.StartsWith('-') || !arg.Contains('/') || arg.Contains("://", StringComparison.Ordinal) || arg.IndexOfAny(['=', '~', '*', '?']) >= 0)
            {
                continue;
            }

            var path = arg;
            while (path.StartsWith("./", StringComparison.Ordinal))
            {
                path = path[2..];
            }

            path = path.TrimEnd('/');
            if (path.Length > 0)
            {
                yield return path;
            }
        }
    }

    private static IEnumerable<string> CommandProblems(ParsedTask task, string field, string[]? argv, string baseName, Func<string, bool> existsOnBase)
    {
        if (argv is null)
        {
            yield break;
        }

        foreach (var path in PathArguments(argv))
        {
            if (task.Deletes.Any(d => Same(d, path)))
            {
                yield return $"task {task.Id} {field} command names `{path}`, which the task deletes";
            }
            else if (!existsOnBase(path) && !task.Creates.Any(c => Same(c, path) || c.StartsWith(path + "/", StringComparison.Ordinal)))
            {
                yield return $"task {task.Id} {field} command names `{path}`, which is not on the base branch {baseName} and is not a path the task creates: commands run at the repository's root";
            }
        }
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.Ordinal);
}
