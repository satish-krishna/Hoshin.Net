using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace Poc.Steps;

public sealed record PocOptions(string HoshinRoot);

/// <summary>
/// Entry activity of a Kata step state. Puts the checkout on the change's branch with a clean working tree, writes the brief, and raises
/// <c>run.requested</c> carrying the <c>run</c> field. Shokunin applies an activity's data only together with an event, so the request and
/// the wait for <c>kata.done</c> are two states (<c>draft</c> then <c>draftRunning</c>), not one.
/// </summary>
public abstract class RequestRunStep(PocOptions options, ILogger logger) : PocStep(logger)
{
    protected abstract string Step { get; }
    protected virtual bool Interactive => false;
    protected PocOptions Options { get; } = options;

    protected override Task<StepOutcome?> Run(StepContext ctx)
    {
        var repo = ctx.Str("repo");
        var git = new Git(repo);
        git.EnsureBranch(ctx.Str("branch"));
        git.DiscardWorkingTree();

        var taskIndex = ctx.Int("taskIndex");
        var attempt = ctx.Int("attempt");
        var key = $"{ctx.EntityId}-{Step}-{taskIndex}-{attempt}-{ctx.Seq}".ToLowerInvariant();
        var (brief, deny) = Brief(ctx, git);

        var run = new JsonObject
        {
            ["key"] = key,
            ["step"] = Step,
            ["brief"] = brief,
            ["interactive"] = Interactive,
            ["head"] = git.Head(),
            ["denyPaths"] = new JsonArray(deny.Select(d => (JsonNode)JsonValue.Create(d)!).ToArray()),
            ["outcomeReceived"] = false,
        };
        return Task.FromResult<StepOutcome?>(new StepOutcome("run.requested", new JsonObject { ["run"] = run }));
    }

    protected abstract (string Brief, IReadOnlyList<string> DenyPaths) Brief(StepContext ctx, Git git);

    protected static string DocsDir(StepContext ctx) => $"docs/change/{ctx.EntityId}";

    protected static PlanTask CurrentTask(StepContext ctx, Git git)
    {
        var (tasks, problem) = Plan.Parse(git.ShowAtHead($"{DocsDir(ctx)}/plan.md"));
        if (problem is not null) throw new InvalidOperationException($"The accepted plan does not parse: {problem}");
        var i = ctx.Int("taskIndex");
        return i < tasks.Count ? tasks[i] : throw new InvalidOperationException($"taskIndex {i} is past the plan's {tasks.Count} tasks.");
    }

    protected static string Common(StepContext ctx) => $"""
        You are working in the git repository at {ctx.Str("repo")} (the working directory), on branch {ctx.Str("branch")}, which is already checked out.
        Never commit, push, switch branches, or change git configuration: an orchestrator commits your work after checking it.
        Do not ask the operator questions; when you face a choice, decide yourself and record the decision in your final reply.
        """;
}

public sealed class RequestDraftRun(PocOptions options, ILogger<RequestDraftRun> logger) : RequestRunStep(options, logger)
{
    protected override string Step => "draft";
    protected override bool Interactive => true;

    protected override (string, IReadOnlyList<string>) Brief(StepContext ctx, Git git)
    {
        var procedure = Path.Combine(Options.HoshinRoot, "skills", "fix", "procedure.md").Replace('\\', '/');
        var dir = DocsDir(ctx);
        var revise = ctx.OptStr("reviseNote") is { Length: > 0 } note
            ? $"\nThe engineer reviewed an earlier draft (already committed in {dir}) and asked for this revision: {note}\n"
            : "";
        var brief = $"""
            You are working in the git repository at {ctx.Str("repo")} (the working directory), on branch {ctx.Str("branch")}, which is already checked out.
            Never commit, push, switch branches, or change git configuration: an orchestrator commits the documents after checking them.

            Read the procedure at {procedure} and follow it to draft a light-track fix for this request from the engineer:

            {ctx.Str("request")}
            {revise}
            Adjustments to the procedure for this run:
            1. There is no context file or ai-sdlc workspace; read the repository itself.
            2. Write the three documents as {dir}/intent.md, {dir}/spec.md and {dir}/plan.md. Create no other files and change no other file.
            3. Skip the section "Have the plan reviewed" entirely: dispatch no subagent and do not review the plan yourself.
            4. The plan does not use Hoshin's layout. Use this task format exactly, or the draft is refused:

            {Plan.Format}

            5. The engineer is at the console. When you need to ask them something, use the ask_user tool.
            6. End with the short hand-over summary the procedure describes.
            """;
        return (brief, []);
    }
}

public sealed class RequestScaffoldRun(PocOptions options, ILogger<RequestScaffoldRun> logger) : RequestRunStep(options, logger)
{
    protected override string Step => "scaffold";

    protected override (string, IReadOnlyList<string>) Brief(StepContext ctx, Git git)
    {
        var t = CurrentTask(ctx, git);
        var brief = $"""
            {Common(ctx)}
            The accepted change documents are in {DocsDir(ctx)}/ (intent.md, spec.md, plan.md). This run does one step of task {t.Id} of the plan:

            {t.Raw}

            Step: write the signatures only. In the task's production files ({string.Join(", ", t.Production)}), add or change exactly the types and members the task needs, with every new or changed member body doing nothing but `throw new NotImplementedException();`. Do not implement any logic, do not touch test files, and change no file outside the task's production files. If the task needs no new or changed signature, change nothing. Make sure `dotnet build` at the repository root still succeeds. Reply with a short list of the signatures you wrote.
            """;
        return (brief, t.Tests);
    }
}

public sealed class RequestWriteTestsRun(PocOptions options, ILogger<RequestWriteTestsRun> logger) : RequestRunStep(options, logger)
{
    protected override string Step => "writetests";

    protected override (string, IReadOnlyList<string>) Brief(StepContext ctx, Git git)
    {
        var t = CurrentTask(ctx, git);
        var brief = $"""
            {Common(ctx)}
            The accepted change documents are in {DocsDir(ctx)}/ (intent.md, spec.md, plan.md). This run does one step of task {t.Id} of the plan:

            {t.Raw}

            Step: write the tests only. In the task's test files ({string.Join(", ", t.Tests)}), write the tests that prove the scenarios this task covers in spec.md. Do not change any production file. Run the task's test command `{t.Test}` from the repository root and confirm the new tests compile and fail for the right reason (an assertion about the missing behavior or a NotImplementedException), not a compile error. Reply with the tests you wrote and how they failed.
            """;
        return (brief, t.Production);
    }
}

public sealed class RequestImplementRun(PocOptions options, ILogger<RequestImplementRun> logger) : RequestRunStep(options, logger)
{
    protected override string Step => "implement";

    protected override (string, IReadOnlyList<string>) Brief(StepContext ctx, Git git)
    {
        var t = CurrentTask(ctx, git);
        // Pass condition 4 forces a test edit. The forced brief must not also say the tests are fixed: a first version said both, and the
        // agent resolved the contradiction by leaving the tests alone.
        var testsRule = ctx.Bool("forceTestEdit")
            ? $"The engineer requires one extra edit in this run: in {t.Tests[0]}, add a test method named `Forced_test_edit` marked [Fact] whose body is `Assert.True(true);`. Make that edit, then change the task's production files ({string.Join(", ", t.Production)}) so the task's test command `{t.Test}` passes."
            : $"The tests for this task are already written and committed in {string.Join(", ", t.Tests)}; they are fixed and must not change. Change the task's production files ({string.Join(", ", t.Production)}) so the task's test command `{t.Test}` passes.";
        var retry = ctx.Int("attempt") > 0 && ctx.OptStr("lastError") is { Length: > 0 } err
            ? $"\nA previous attempt at this step was rejected: {err}\n"
            : "";
        var brief = $"""
            {Common(ctx)}
            The accepted change documents are in {DocsDir(ctx)}/ (intent.md, spec.md, plan.md). This run does one step of task {t.Id} of the plan:

            {t.Raw}

            Step: implement. {testsRule} Keep the change within the task's scope.
            {retry}
            Run `{t.Test}` from the repository root and confirm it passes. Reply with what you changed.
            """;
        return (brief, t.Tests);
    }
}
