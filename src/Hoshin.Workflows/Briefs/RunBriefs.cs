using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Hoshin.Workflow.Documents;
using Hoshin.Workflows.Activities;
using Hoshin.Workflows.Contracts;

namespace Hoshin.Workflows.Briefs;

/// <summary>
/// The brief of each Kata step: this change, this task, these files. The skill says how to do the work and the run-spec says what is allowed,
/// so a brief states neither a permission nor what happens next. A step's scope is described by what it produces, not by what it may not touch.
/// </summary>
public static class RunBriefs
{
    /// <summary>
    /// The brief for <paramref name="step"/>. Scaffold, write-tests and implement need the plan <paramref name="task"/>; draft and review work on the whole change and take none.
    /// </summary>
    public static string For(KataStep step, ActivityContext ctx, ParsedTask? task)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (task is null && step is KataStep.Scaffold or KataStep.WriteTests or KataStep.Implement)
        {
            throw new ArgumentNullException(nameof(task), $"The {step.ToWire()} brief needs the plan task.");
        }

        return step switch
        {
            KataStep.Draft => Draft(ctx),
            KataStep.Scaffold => Scaffold(ctx, task!),
            KataStep.WriteTests => WriteTests(ctx, task!),
            KataStep.Implement => Implement(ctx, task!),
            KataStep.Review => Review(ctx),
            _ => throw new ArgumentOutOfRangeException(nameof(step), step, "Not a Kata step."),
        };
    }

    private static string ChangeDocs(ActivityContext ctx) =>
        $"{ctx.Str("masterRepo").Replace('\\', '/').TrimEnd('/')}/{ctx.Str("changeDir").Replace('\\', '/').Trim('/')}";

    private static string Draft(ActivityContext ctx)
    {
        var dir = ctx.Str("changeDir").Replace('\\', '/').Trim('/');
        var b = new StringBuilder();
        b.AppendLine(CultureInfo.InvariantCulture, $"# Light-track fix for change {ctx.EntityId}");
        b.AppendLine();
        b.AppendLine(CultureInfo.InvariantCulture, $"The documents belong to the repository at {ctx.Str("masterRepo")}, on branch {ctx.Str("masterBranch")}, which is checked out. Write the three change documents there: `{dir}/intent.md`, `{dir}/spec.md` and `{dir}/plan.md`.");
        b.AppendLine();
        b.AppendLine("The request from the engineer:");
        b.AppendLine();
        b.AppendLine(ctx.OptStr("request") ?? "(no request text)");
        if (ctx.OptStr("reviseNote") is { Length: > 0 } note)
        {
            b.AppendLine();
            b.AppendLine(CultureInfo.InvariantCulture, $"The engineer reviewed an earlier draft of these documents and asked for this revision: {note}");
        }

        b.AppendLine();
        b.AppendLine(CultureInfo.InvariantCulture, $"The code to change is in the product repository at {ctx.OptStr("repo") ?? ctx.Str("masterRepo")}, whose base branch is {ctx.OptStr("base") ?? "its default branch"}. Plan tasks name their repository and list their paths from that repository's root.");
        b.AppendLine();
        b.AppendLine("The engineer is at the console: when something is unclear, ask them. End with the short hand-over summary the skill describes.");
        return b.ToString();
    }

    private static string Scaffold(ActivityContext ctx, ParsedTask task)
    {
        var b = TaskHeader(ctx, task, "scaffold");
        b.AppendLine("The step: write the signatures. In the task's production files, add or change the types and members the task lists below, each new or changed member with a body that is only `throw new NotImplementedException();`. The task's tests are written by the next step, and the logic by the one after it.");
        b.AppendLine();
        b.AppendLine(task.Signatures.Count > 0 ? "Signatures:" : "The task lists no signatures: change nothing and say so.");
        foreach (var signature in task.Signatures)
        {
            b.AppendLine(CultureInfo.InvariantCulture, $"- `{signature}`");
        }

        b.AppendLine();
        b.AppendLine("Make sure the repository still builds. Reply with the signatures you wrote.");
        return b.ToString();
    }

    private static string WriteTests(ActivityContext ctx, ParsedTask task)
    {
        var b = TaskHeader(ctx, task, "write-tests");
        b.AppendLine("The step: write the tests. In the task's test files, write the tests that prove the scenarios this task covers in spec.md, against the signatures already in the production files. The production code is the next step's.");
        b.AppendLine();
        b.AppendLine(CultureInfo.InvariantCulture, $"Run {TestCommand(task)} and confirm the new tests compile and fail for the right reason: an assertion about the missing behavior or a NotImplementedException, not a compile error. Reply with the tests you wrote and how they failed.");
        return b.ToString();
    }

    private static string Implement(ActivityContext ctx, ParsedTask task)
    {
        var b = TaskHeader(ctx, task, "implement");
        b.AppendLine("The step: implement. The task's tests are already written and committed, and they define the behavior. In the task's production files, write the code that makes them pass, and keep the change within the task's scope.");
        if (ctx.Int("attempt") > 0)
        {
            b.AppendLine();
            b.AppendLine("A previous attempt at this step was not accepted:");
            if (ctx.OptStr("lastError") is { Length: > 0 } error)
            {
                b.AppendLine(CultureInfo.InvariantCulture, $"- {error}");
            }

            foreach (var problem in (ctx.Data["problems"] as JsonArray ?? []).Select(p => p?.GetValue<string>()).Where(p => !string.IsNullOrWhiteSpace(p)))
            {
                b.AppendLine(CultureInfo.InvariantCulture, $"- {problem}");
            }
        }

        b.AppendLine();
        b.AppendLine(CultureInfo.InvariantCulture, $"Run {TestCommand(task)} and confirm it passes. Reply with what you changed.");
        return b.ToString();
    }

    private static string Review(ActivityContext ctx)
    {
        var b = new StringBuilder();
        b.AppendLine(CultureInfo.InvariantCulture, $"# Review for change {ctx.EntityId}");
        b.AppendLine();
        b.AppendLine(CultureInfo.InvariantCulture, $"Review the whole change: the commits on branch {ctx.Str("branch")} of the product repository at {ctx.Str("repo")} beyond {ctx.OptStr("base") ?? "its base branch"}, against the accepted documents in {ChangeDocs(ctx)}/ (intent.md, spec.md, plan.md).");
        b.AppendLine();
        b.AppendLine(CultureInfo.InvariantCulture, $"Write the review to `build/review.md` in {ChangeDocs(ctx)}/, as the review skill describes: a fenced `jsonc` front matter block with the layout, then one section for this review with its findings.");
        return b.ToString();
    }

    private static StringBuilder TaskHeader(ActivityContext ctx, ParsedTask task, string stepName)
    {
        var b = new StringBuilder();
        b.AppendLine(CultureInfo.InvariantCulture, $"# Task {task.Id}: {task.Name} ({stepName})");
        b.AppendLine();
        b.AppendLine(CultureInfo.InvariantCulture, $"The work is in the repository at {ctx.Str("repo")}, on branch {ctx.Str("branch")}, which is checked out. The accepted change documents are in {ChangeDocs(ctx)}/ (intent.md, spec.md, plan.md). This run does one step of task {task.Id} of the plan:");
        b.AppendLine();
        b.AppendLine(task.Text);
        b.AppendLine();
        AppendPaths(b, "Creates", task.Creates);
        AppendPaths(b, "Updates", task.Updates);
        b.AppendLine();
        return b;
    }

    private static void AppendPaths(StringBuilder b, string label, List<string> paths)
    {
        if (paths.Count > 0)
        {
            b.AppendLine(CultureInfo.InvariantCulture, $"{label}: {string.Join(", ", paths.Select(p => $"`{p}`"))}");
        }
    }

    private static string TestCommand(ParsedTask task) =>
        task.Test is { Length: > 0 } argv ? $"the task's test command `{string.Join(' ', argv)}` from the repository root" : "the repository's tests";
}
