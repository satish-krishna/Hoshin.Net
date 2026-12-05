using System.Text.Json.Nodes;
using Hoshin.Workflow.Documents;
using Hoshin.Workflow.Engine;
using Hoshin.Workflow.Git;
using Hoshin.Workflows.Activities;
using Hoshin.Workflows.Git;
using Microsoft.Extensions.Logging;
using Shokunin.Statecharts.Runtime;

namespace Hoshin.Workflows.Steps;

/// <summary>
/// The judge after the scaffold run. It reconciles with git, then checks the run changed only the task's production files, that every added member body
/// only throws (C# only), and that the task still compiles, and commits the stubs with the task's trailers. Every outcome carries <c>judgedKey</c>.
/// </summary>
public sealed class ScaffoldJudge(
    Reconcile reconcile,
    ChangeGit git,
    IGitDiff diff,
    PlanReader planReader,
    TaskCommits commits,
    IAllowListedCommandRunner runner)
{
    /// <summary>The problem a task in a language other than C# raises.</summary>
    public const string CSharpOnly = "scaffold check supports C# only";

    private static readonly TimeSpan CompileTimeout = TimeSpan.FromMinutes(10);
    private static readonly string[] DataExtensions = [".csproj", ".fsproj", ".vbproj", ".sln", ".slnx", ".props", ".targets", ".json", ".xml", ".config", ".resx", ".yml", ".yaml", ".md", ".txt"];

    /// <summary>
    /// <c>scaffold.passed</c> once the stubs are committed (a second run finds the commit and runs nothing), <c>scaffold.failed</c> with every problem found,
    /// or <c>draft.changedAfterAccept</c> on drift, which is checked before anything is read or committed.
    /// </summary>
    public ActivityResult Judge(ActivityContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var judgedKey = ctx.RunKey;
        if (reconcile.DriftEvent(ctx) is { } drift)
        {
            return ActivityResult.Raise(drift, new JsonObject { ["judgedKey"] = judgedKey });
        }

        var repo = ctx.Str("repo");
        var branch = ctx.Str("branch");
        var current = git.CurrentBranch(repo);
        if (!string.Equals(current, branch, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"{repo} is on {(current is null ? "a detached HEAD" : $"branch '{current}'")}, not the change branch '{branch}'; refusing to judge the scaffold.");
        }

        var tasks = AcceptedPlan.Tasks(git, planReader, ctx);
        var index = ctx.Int("taskIndex");
        var task = index >= 0 && index < tasks.Count
            ? tasks[index]
            : throw new InvalidOperationException($"taskIndex {index} is outside the accepted plan's {tasks.Count} tasks.");
        if (commits.Has(repo, branch, ctx.Str("base"), task.Id, TaskCommits.Stubs))
        {
            return Passed(ctx, judgedKey);
        }

        var head = ctx.Obj("run")?["head"] is JsonValue h && h.TryGetValue<string>(out var runHead)
            ? runHead
            : throw new InvalidOperationException("Entity data has no run.head: there is no start commit to compare the scaffold with.");
        var changed = git.ChangesSince(repo, head);
        var problems = ShapeProblems(task, changed);
        if (problems.Count == 0)
        {
            problems.AddRange(BodyProblems(repo, head, changed));
        }

        if (problems.Count == 0)
        {
            problems.AddRange(CompileProblems(repo, task));
        }

        if (problems.Count > 0)
        {
            return Failed(ctx, judgedKey, problems);
        }

        var commit = git.CommitMarker(repo, branch, changed, TaskCommits.Paragraphs(TaskCommits.StubsSubject(task.Id), task.Id, TaskCommits.Stubs));
        return commit.Ok
            ? Passed(ctx, judgedKey)
            : throw new InvalidOperationException($"could not commit the stubs in {repo}: {commit.Error}");
    }

    private static List<string> ShapeProblems(ParsedTask task, IReadOnlyList<string> changed)
    {
        if (changed.Count == 0)
        {
            return [$"the scaffold run changed nothing: task {task.Id} lists signatures to stub"];
        }

        var allowed = TaskPaths.ProductionFiles(task).ToHashSet(StringComparer.Ordinal);
        var outside = changed.Where(p => !allowed.Contains(p)).ToList();
        if (outside.Count > 0)
        {
            return [$"the scaffold changed files outside task {task.Id}'s production files: {string.Join(", ", outside)}"];
        }

        // A task is C# when its production changes include a .cs file; other files (a project file, a config) are covered by the compile.
        return changed.Any(IsCSharp) || changed.All(IsData) ? [] : [CSharpOnly];
    }

    private static bool IsCSharp(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    private static bool IsData(string path) => DataExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    private List<string> BodyProblems(string repo, string head, IReadOnlyList<string> changed)
    {
        var problems = new List<string>();
        foreach (var path in changed.Where(IsCSharp).Where(p => File.Exists(Path.Combine(repo, p))))
        {
            problems.AddRange(StubBodies.Problems(path, File.ReadAllText(Path.Combine(repo, path)), diff.AddedLines(repo, head, path)));
        }

        return problems;
    }

    private List<string> CompileProblems(string repo, ParsedTask task)
    {
        if (BuildArgv(task) is not { } argv)
        {
            return [$"task {task.Id} has no compile command and its test command is not `dotnet test`, so the scaffold cannot be built: add a compile command to the task"];
        }

        var result = runner.Run(repo, argv, CompileTimeout);
        return result.Ok ? [] : [CommandFailure.Describe(argv, result, CompileTimeout, "fails after the scaffold")];
    }

    /// <summary>The task's compile command, else the build behind its <c>dotnet test</c> command, else null.</summary>
    private static string[]? BuildArgv(ParsedTask task)
    {
        if (task.Compile is { Length: > 0 } compile)
        {
            return compile;
        }

        if (task.Test is not { Length: >= 2 } test
            || !string.Equals(Path.GetFileNameWithoutExtension(test[0]), "dotnet", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(test[1], "test", StringComparison.Ordinal))
        {
            return null;
        }

        var target = PlanPathRules.PathArguments(test)
            .FirstOrDefault(p => !p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase));
        return target is null ? ["dotnet", "build"] : ["dotnet", "build", target];
    }

    private static ActivityResult Passed(ActivityContext ctx, string? judgedKey) =>
        ActivityResult.Raise("scaffold.passed", new JsonObject { ["problems"] = new JsonArray(), ["judgedKey"] = judgedKey });

    private static ActivityResult Failed(ActivityContext ctx, string? judgedKey, List<string> problems) =>
        ActivityResult.Raise("scaffold.failed", new JsonObject
        {
            ["problems"] = new JsonArray([.. problems.Select(p => (JsonNode?)JsonValue.Create(p))]),
            ["lastError"] = string.Join('\n', problems),
            ["stuckFrom"] = ctx.State,
            ["judgedKey"] = judgedKey,
        });
}

/// <summary>The activity (<c>judge-scaffold</c>) the chart's <c>judgeScaffold</c> state runs after the scaffold run reports done. The decisions are <see cref="ScaffoldJudge"/>'s.</summary>
public sealed class JudgeScaffoldStep(ILogger<JudgeScaffoldStep> logger, IEntityStore entities, ScaffoldJudge judge) : ActivityStep(logger, entities)
{
    /// <summary>The activity id the chart's <c>judgeScaffold</c> state names.</summary>
    public const string Id = "judge-scaffold";

    /// <inheritdoc />
    protected override Task<ActivityResult> Run(ActivityContext ctx, CancellationToken ct) => Task.FromResult(judge.Judge(ctx));
}
