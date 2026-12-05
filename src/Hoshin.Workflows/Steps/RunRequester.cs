using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hoshin.Workflow.Documents;
using Hoshin.Workflow.Engine;
using Hoshin.Workflows.Activities;
using Hoshin.Workflows.Briefs;
using Hoshin.Workflows.Contracts;
using Hoshin.Workflows.Git;

namespace Hoshin.Workflows.Steps;

/// <summary>
/// Decides what a Kata step state asks of the Workbench. It reads git, never the working tree, and it throws when the facts it needs are missing,
/// which <see cref="RequestRunStep"/> turns into <c>step.error</c>: a request with a missing head or an unknown step is never written.
/// </summary>
public sealed class RunRequester(Reconcile reconcile, ChangeGit git, PlanReader planReader)
{
    /// <summary>
    /// Raises the drift event when an accepted document changed in git; otherwise settles with the <c>run</c> request for the step named by the
    /// entity's current state. Draft does not reconcile: it rewrites the documents, and the chart has no drift transition out of it.
    /// </summary>
    public ActivityResult Request(ActivityContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var step = KataSteps.FromState(ctx.State)
            ?? throw new InvalidOperationException($"State '{ctx.State}' is not a Kata step: no run can be requested from it.");

        if (step != KataStep.Draft && reconcile.DriftEvent(ctx) is { } drift)
        {
            return ActivityResult.Raise(drift);
        }

        var inMaster = step is KataStep.Draft or KataStep.Review;
        var repo = ctx.Str(inMaster ? "masterRepo" : "repo");
        var branch = ctx.Str(inMaster ? "masterBranch" : "branch");
        var head = git.Tip(repo, branch)
            ?? throw new InvalidOperationException($"Branch '{branch}' does not exist in {repo}, so a {step.ToWire()} run has no commit to start on.");

        var (task, deny) = step is KataStep.Scaffold or KataStep.WriteTests or KataStep.Implement ? TaskAndDenyPaths(step, ctx) : (null, []);
        var taskIndex = ctx.Int("taskIndex");
        var attempt = ctx.Int("attempt");
        var run = new RunRequest(
            string.Create(CultureInfo.InvariantCulture, $"{ctx.EntityId}-{step.ToWire()}-{taskIndex}-{attempt}-{ctx.Seq}").ToLowerInvariant(),
            step,
            repo,
            branch,
            head,
            step switch { KataStep.Draft => "fix", KataStep.Review => "review", _ => "implement" },
            RunBriefs.For(step, ctx, task),
            deny,
            step == KataStep.Draft);
        return ActivityResult.Settle(new JsonObject { ["run"] = JsonSerializer.SerializeToNode(run, RunContract.Json) });
    }

    private (ParsedTask Task, IReadOnlyList<string> DenyPaths) TaskAndDenyPaths(KataStep step, ActivityContext ctx)
    {
        var tasks = ReadPlan(ctx);
        var index = ctx.Int("taskIndex");
        if (index < 0 || index >= tasks.Count)
        {
            throw new InvalidOperationException($"taskIndex {index} is outside the accepted plan's {tasks.Count} tasks.");
        }

        var task = tasks[index];
        IReadOnlyList<string> deny = step switch
        {
            KataStep.Scaffold => TestFiles(task),
            KataStep.WriteTests => ProductionFiles(task),
            _ => [.. TestFiles(task), .. tasks.Take(index).SelectMany(TestFiles)],
        };
        return (task, [.. deny.Distinct(StringComparer.Ordinal)]);
    }

    private List<ParsedTask> ReadPlan(ActivityContext ctx)
    {
        var dir = ctx.Str("changeDir").Replace('\\', '/').TrimEnd('/');
        var text = git.ReadAt(ctx.Str("masterRepo"), ctx.Str("masterBranch"), $"{dir}/plan.md");
        var read = planReader.Read(text, $"{dir}/plan.md", null, ctx.OptStr("system"));
        return read.Problems.Count > 0
            ? throw new InvalidOperationException($"The accepted plan does not parse: {string.Join("; ", read.Problems.Select(p => p.Message))}")
            : read.Document.Tasks;
    }

    private static IEnumerable<string> ChangedPaths(ParsedTask task) =>
        task.Creates.Concat(task.Updates).Select(p => p.Replace('\\', '/'));

    private static bool IsTest(ParsedTask task, string path) =>
        TestPathClassifier.IsTestPath(path, WorkflowPlan.DefaultTestPatterns, task.Test is { Length: > 0 } argv ? TestPathClassifier.ExtractTestFilesFromArgv(argv) : null);

    private static List<string> TestFiles(ParsedTask task) => [.. ChangedPaths(task).Where(p => IsTest(task, p))];

    private static List<string> ProductionFiles(ParsedTask task) => [.. ChangedPaths(task).Where(p => !IsTest(task, p))];
}
