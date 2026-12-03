using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace Poc.Steps;

/// <summary>
/// Shared shape of a judge: put the checkout on the change's branch, and skip the work when HEAD already carries this run's trailer (a
/// relaunch after a host crash that happened after the commit). Every judge reads git, never the Kata outcome.
/// </summary>
public abstract class JudgeStep(ILogger logger) : PocStep(logger)
{
    protected static readonly TimeSpan TestTimeout = TimeSpan.FromMinutes(10);

    protected static string RunKey(StepContext ctx) =>
        ctx.Obj("run")?["key"]?.GetValue<string>() ?? throw new InvalidOperationException("Entity data has no run.key.");

    protected static string DocsDir(StepContext ctx) => $"docs/change/{ctx.EntityId}";

    protected static StepOutcome Fail(string evt, string why, JsonObject? extra = null)
    {
        var payload = extra ?? new JsonObject();
        payload["lastError"] = why;
        return new StepOutcome(evt, payload);
    }

    protected static (Git Git, bool AlreadyCommitted) Open(StepContext ctx)
    {
        var git = new Git(ctx.Str("repo"));
        var branch = ctx.Str("branch");
        if (git.CurrentBranch() != branch)
            throw new InvalidOperationException($"The checkout is on '{git.CurrentBranch()}', not the change's branch '{branch}'; refusing to judge.");
        return (git, git.HeadRunTrailer() == RunKey(ctx));
    }

    /// <summary>Git wins: the plan at HEAD must be the plan that was accepted.</summary>
    protected static StepOutcome? Reconcile(StepContext ctx, Git git)
    {
        var accepted = ctx.OptStr("planHash");
        var current = git.BlobAtHead($"{DocsDir(ctx)}/plan.md");
        return current == accepted
            ? null
            : Fail("draft.changedAfterAccept", $"The plan at HEAD ({current ?? "missing"}) is not the accepted plan ({accepted}).");
    }

    protected static PlanTask Task(StepContext ctx, Git git)
    {
        var (tasks, problem) = Plan.Parse(git.ShowAtHead($"{DocsDir(ctx)}/plan.md"));
        if (problem is not null) throw new InvalidOperationException(problem);
        return tasks[ctx.Int("taskIndex")];
    }

    protected static ProcResult Build(StepContext ctx) =>
        Proc.Shell(ctx.OptStr("buildCommand") ?? "dotnet build", ctx.Str("repo"), TestTimeout);

    protected static string List(IEnumerable<string> paths) => string.Join(", ", paths);
}

public sealed class JudgeDraftStep(ILogger<JudgeDraftStep> logger) : JudgeStep(logger)
{
    protected override Task<StepOutcome?> Run(StepContext ctx)
    {
        var (git, done) = Open(ctx);
        var dir = DocsDir(ctx);
        if (!done)
        {
            var changed = git.ChangedPaths();
            var outside = changed.Where(p => !p.StartsWith(dir + "/", StringComparison.Ordinal)).ToList();
            if (outside.Count > 0)
                return Result(Fail("draft.invalid", $"The draft changed files outside {dir}/: {List(outside)}"));

            foreach (var doc in new[] { "intent.md", "spec.md", "plan.md" })
                if (!File.Exists(Path.Combine(ctx.Str("repo"), dir, doc)))
                    return Result(Fail("draft.invalid", $"{dir}/{doc} is missing."));

            var (tasks, problem) = Plan.Parse(File.ReadAllText(Path.Combine(ctx.Str("repo"), dir, "plan.md")));
            if (problem is not null) return Result(Fail("draft.invalid", $"The plan does not parse: {problem}"));

            if (changed.Count > 0) git.CommitAll($"docs(change): {ctx.EntityId} intent, spec and plan", RunKey(ctx));
        }

        var plan = Plan.Parse(git.ShowAtHead($"{dir}/plan.md")).Tasks;
        return Result(new StepOutcome("draft.valid", new JsonObject
        {
            ["taskCount"] = plan.Count,
            ["acceptedCommit"] = git.Head(),
            ["lastError"] = null,
        }));
    }

    private static Task<StepOutcome?> Result(StepOutcome o) => System.Threading.Tasks.Task.FromResult<StepOutcome?>(o);
}

/// <summary>Records what was accepted. Runs on every <c>draft.accepted</c>, so accepting again after a hand edit records the new plan.</summary>
public sealed class AcceptStep(ILogger<AcceptStep> logger) : JudgeStep(logger)
{
    protected override Task<StepOutcome?> Run(StepContext ctx)
    {
        // Reads the change's branch by ref and never touches the checkout: another change may be building in it.
        var git = new Git(ctx.Str("repo"));
        var branch = ctx.Str("branch");
        var path = $"{DocsDir(ctx)}/plan.md";
        var (tasks, problem) = Plan.Parse(git.ShowAtHead(path, branch));
        StepOutcome outcome = problem is not null
            ? Fail("accept.invalid", $"The committed plan does not parse: {problem}")
            : new StepOutcome("accepted", new JsonObject
            {
                ["acceptedCommit"] = git.RevParse(branch),
                ["planHash"] = git.BlobAtHead(path, branch),
                ["taskCount"] = tasks.Count,
                ["attempt"] = 0,
                ["lastError"] = null,
            });
        return System.Threading.Tasks.Task.FromResult<StepOutcome?>(outcome);
    }
}

public sealed class JudgeScaffoldStep(ILogger<JudgeScaffoldStep> logger) : JudgeStep(logger)
{
    protected override Task<StepOutcome?> Run(StepContext ctx)
    {
        var (git, done) = Open(ctx);
        if (done) return Out(new StepOutcome("scaffold.passed"));
        if (Reconcile(ctx, git) is { } drift) return Out(drift);

        var t = Task(ctx, git);
        var outside = git.ChangedPaths().Except(t.Production).ToList();
        if (outside.Count > 0) return Out(Fail("scaffold.failed", $"The scaffold changed files outside {t.Id}'s production files: {List(outside)}"));

        var build = Build(ctx);
        if (!build.Ok) return Out(Fail("scaffold.failed", $"The build fails after the scaffold:\n{build.Tail()}"));

        git.CommitAll($"chore(stubs): {t.Id} signatures", RunKey(ctx), allowEmpty: true);
        return Out(new StepOutcome("scaffold.passed", new JsonObject { ["lastError"] = null }));
    }

    private static Task<StepOutcome?> Out(StepOutcome o) => System.Threading.Tasks.Task.FromResult<StepOutcome?>(o);
}

public sealed class JudgeRedStep(ILogger<JudgeRedStep> logger) : JudgeStep(logger)
{
    protected override Task<StepOutcome?> Run(StepContext ctx)
    {
        var (git, done) = Open(ctx);
        if (done) return Out(new StepOutcome("red.observed"));
        if (Reconcile(ctx, git) is { } drift) return Out(drift);

        var t = Task(ctx, git);
        var changed = git.ChangedPaths();
        if (changed.Count == 0) return Out(Fail("red.failed", "The write-tests run changed nothing."));
        var outside = changed.Except(t.Tests).ToList();
        if (outside.Count > 0) return Out(Fail("red.failed", $"The write-tests run changed files outside {t.Id}'s test files: {List(outside)}"));

        var build = Build(ctx);
        if (!build.Ok) return Out(Fail("red.failed", $"The build fails with the new tests:\n{build.Tail()}"));

        var test = Proc.Shell(t.Test, ctx.Str("repo"), TestTimeout);
        if (test.Ok) return Out(Fail("red.failed", $"`{t.Test}` passes before the implementation; the tests prove nothing."));

        git.CommitAll($"test: {t.Id} {t.Title}", RunKey(ctx));
        return Out(new StepOutcome("red.observed", new JsonObject { ["lastError"] = null }));
    }

    private static Task<StepOutcome?> Out(StepOutcome o) => System.Threading.Tasks.Task.FromResult<StepOutcome?>(o);
}

public sealed class JudgeGreenStep(ILogger<JudgeGreenStep> logger) : JudgeStep(logger)
{
    protected override Task<StepOutcome?> Run(StepContext ctx)
    {
        var (git, done) = Open(ctx);
        if (done) return Out(Passed(ctx));
        if (Reconcile(ctx, git) is { } drift) return Out(drift);

        var t = Task(ctx, git);
        var touchedTests = git.ChangedPaths().Intersect(t.Tests).ToList();
        if (touchedTests.Count > 0) return Out(Failed(ctx, $"The implementation changed the task's test files: {List(touchedTests)}"));

        var test = Proc.Shell(t.Test, ctx.Str("repo"), TestTimeout);
        if (!test.Ok) return Out(Failed(ctx, $"`{t.Test}` fails:\n{test.Tail()}"));

        git.CommitAll($"fix: {t.Id} {t.Title}", RunKey(ctx));
        return Out(Passed(ctx));
    }

    private static StepOutcome Passed(StepContext ctx) => new("task.passed", new JsonObject
    {
        ["taskIndex"] = ctx.Int("taskIndex") + 1,
        ["attempt"] = 0,
        ["lastError"] = null,
    });

    private static StepOutcome Failed(StepContext ctx, string why) =>
        Fail("task.failed", why, new JsonObject { ["attempt"] = ctx.Int("attempt") + 1 });

    private static Task<StepOutcome?> Out(StepOutcome o) => System.Threading.Tasks.Task.FromResult<StepOutcome?>(o);
}
