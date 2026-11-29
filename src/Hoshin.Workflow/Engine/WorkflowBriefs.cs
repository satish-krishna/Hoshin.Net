using System.Globalization;
using System.Text;
using Hoshin.Workflow.Common;
using Hoshin.Workflow.Documents;

namespace Hoshin.Workflow.Engine;

/// <summary>
/// Builds the harness-neutral prompt and output contract handed to an agent for a given step.
/// Role procedures live in <c>skills/&lt;role&gt;/procedure.md</c> and never mention CLI commands, hooks, or harness tools.
/// </summary>
public static class WorkflowBriefs
{
    public const int MaxInjectedChars = 9800;

    public static AgentTask Implement(WorkflowState state, WorkflowTask task, int attempt, IReadOnlyList<string> handoff)
    {
        var b = new StringBuilder();
        b.AppendLine(CultureInfo.InvariantCulture, $"# Task {task.Id}: {task.Title}");
        b.AppendLine();
        b.AppendLine(task.Text);
        b.AppendLine();
        b.AppendLine(CultureInfo.InvariantCulture, $"Repository: {state.RepositoryPathFor(task)}");
        b.AppendLine(CultureInfo.InvariantCulture, $"Kind: {task.Kind.ToWire()}");
        AppendPaths(b, "Creates", task.Creates);
        AppendPaths(b, "Updates", task.Updates);
        AppendPaths(b, "Deletes", task.Deletes);
        if (task.Test is { Length: > 0 })
        {
            b.AppendLine(CultureInfo.InvariantCulture, $"Test command for this task: `{string.Join(' ', task.Test)}`");
        }
        else
        {
            b.AppendLine("Test command for this task: none (no testable behavior; the repository's `build.finish` checks prove this task).");
        }

        if (task.Compile is { Length: > 0 })
        {
            b.AppendLine(CultureInfo.InvariantCulture, $"Compile command for this task: `{string.Join(' ', task.Compile)}`");
        }

        b.AppendLine();
        b.AppendLine("## What to hand back");
        b.AppendLine();
        b.AppendLine(task.Kind switch
        {
            PlanTaskKind.RedGreen => "1. Write the new failing test first, verify it fails for the right reason, then implement the production change so the test passes.",
            PlanTaskKind.TestOnly => "1. This task changes only tests: make the test change it describes without changing any production file, and leave its test command passing. It is committed as one `test` commit; Red is recorded as not observed.",
            PlanTaskKind.Docs => "1. This task changes documentation only: make the documentation change it describes without changing code, configuration or tests.",
            _ => "1. This task has no testable behavior: make the required non-test change without adding or modifying test files. The repository's `build.finish` checks prove it.",
        });
        b.AppendLine("2. Edit only the working tree. Do not commit, stage, or push, and do not edit `.hoshin/`, `.git/`, or `.agents/`.");
        b.AppendLine(task.Kind.HasTest()
            ? "3. Reply with two or three sentences summarizing what you changed and what test proves it."
            : "3. Reply with two or three sentences summarizing what you changed.");

        if (handoff.Count > 0)
        {
            b.AppendLine();
            b.AppendLine(CultureInfo.InvariantCulture, $"## Attempt {attempt}: the previous attempt was not accepted");
            b.AppendLine();
            foreach (var reason in handoff)
            {
                b.AppendLine(CultureInfo.InvariantCulture, $"- {reason}");
            }

            b.AppendLine();
            b.AppendLine("Nothing was committed from the previous attempt. Your working-tree edits remain; fix the issues above and leave the tests passing.");
        }

        return new AgentTask("implement", task.Id, attempt, LoadRoleProcedure(state.SkillsRoot, "implement"), b.ToString(), task.Repo);
    }

    public static AgentTask FixCheckFailure(
        WorkflowState state,
        WorkflowCheckRun check,
        string taskId,
        int attempt,
        string? targetRepo,
        int retryNumber,
        IReadOnlyList<string> handoff)
    {
        var hookName = string.IsNullOrWhiteSpace(check.FailedHookId) ? "build.finish" : check.FailedHookId;
        var b = new StringBuilder();
        b.AppendLine(CultureInfo.InvariantCulture, $"# Task {taskId}: Fix failing check `{hookName}` (retry {retryNumber} of {check.GateRetries})");
        b.AppendLine();
        b.AppendLine(CultureInfo.InvariantCulture, $"The `build.finish` check `{hookName}` failed at `{WorkflowEngine.Short(check.Head)}`. Fix the fault it reports so all checks pass.");
        b.AppendLine();
        b.AppendLine(CultureInfo.InvariantCulture, $"Repository: {state.RepositoryPathForRepo(targetRepo)}");
        b.AppendLine();
        b.AppendLine("## Check output");
        b.AppendLine();
        b.AppendLine(string.IsNullOrWhiteSpace(check.Output) ? "(no output)" : check.Output.Trim());
        AppendFixHandback(b, attempt, handoff);
        return new AgentTask("implement", taskId, attempt, LoadRoleProcedure(state.SkillsRoot, "implement"), b.ToString(), targetRepo);
    }

    public static AgentTask FixReviewFindings(
        WorkflowState state,
        WorkflowReviewRun review,
        string taskId,
        int attempt,
        string? targetRepo,
        string instructions,
        IReadOnlyList<string> handoff)
    {
        var b = new StringBuilder();
        b.AppendLine(CultureInfo.InvariantCulture, $"# Task {taskId}: Fix review {review.ReviewNumber} findings");
        b.AppendLine();
        b.AppendLine(CultureInfo.InvariantCulture, $"Engineer's fix instructions: {instructions}");
        b.AppendLine();
        b.AppendLine(CultureInfo.InvariantCulture, $"Repository: {state.RepositoryPathForRepo(targetRepo)}");

        var findings = FilterFindingsForRepo(state.HighReviewFindings, targetRepo);
        if (findings.Count > 0)
        {
            b.AppendLine();
            b.AppendLine("## High-severity findings from review " + review.ReviewNumber);
            b.AppendLine();
            foreach (var f in findings)
            {
                var loc = string.IsNullOrWhiteSpace(f.Repo) ? $"{f.File}:{f.Line}" : $"{f.Repo}, {f.File}:{f.Line}";
                b.AppendLine(CultureInfo.InvariantCulture, $"- **{f.Id}** ({loc}): {f.Text}");
            }
        }

        AppendFixHandback(b, attempt, handoff);
        return new AgentTask("implement", taskId, attempt, LoadRoleProcedure(state.SkillsRoot, "implement"), b.ToString(), targetRepo);
    }

    public static AgentTask FixDeclinedApproval(
        WorkflowState state,
        WorkflowApproval approval,
        string taskId,
        int attempt,
        string? targetRepo,
        string? extraInstructions,
        IReadOnlyList<string> handoff)
    {
        var b = new StringBuilder();
        b.AppendLine(CultureInfo.InvariantCulture, $"# Task {taskId}: Address declined approval");
        b.AppendLine();
        b.AppendLine(CultureInfo.InvariantCulture, $"Decline reason: {approval.Note}");
        if (!string.IsNullOrWhiteSpace(extraInstructions))
        {
            b.AppendLine(CultureInfo.InvariantCulture, $"Engineer's additional instructions: {extraInstructions}");
        }

        b.AppendLine();
        b.AppendLine(CultureInfo.InvariantCulture, $"Repository: {state.RepositoryPathForRepo(targetRepo)}");
        AppendFixHandback(b, attempt, handoff);
        return new AgentTask("implement", taskId, attempt, LoadRoleProcedure(state.SkillsRoot, "implement"), b.ToString(), targetRepo);
    }

    private static List<ReviewFindingSummary> FilterFindingsForRepo(List<ReviewFindingSummary>? findings, string? targetRepo)
    {
        if (findings is null || findings.Count == 0)
        {
            return [];
        }

        if (string.IsNullOrWhiteSpace(targetRepo))
        {
            return [.. findings];
        }

        var matching = findings.Where(f => string.IsNullOrWhiteSpace(f.Repo) || string.Equals(f.Repo, targetRepo, StringComparison.Ordinal)).ToList();
        return matching.Count > 0 ? matching : [.. findings];
    }

    private static void AppendFixHandback(StringBuilder b, int attempt, IReadOnlyList<string> handoff)
    {
        b.AppendLine();
        b.AppendLine("## What to hand back");
        b.AppendLine();
        b.AppendLine("1. Add or update a regression test where behavior changed, fix the fault, and verify tests pass.");
        b.AppendLine("2. Edit only the working tree. Do not commit, stage, or push, and do not edit `.hoshin/`, `.git/`, or `.agents/`.");
        b.AppendLine("3. Reply with two or three sentences summarizing the fix.");
        if (handoff.Count > 0)
        {
            b.AppendLine();
            b.AppendLine(CultureInfo.InvariantCulture, $"## Attempt {attempt}: the previous fix attempt was not accepted");
            b.AppendLine();
            foreach (var reason in handoff)
            {
                b.AppendLine(CultureInfo.InvariantCulture, $"- {reason}");
            }
        }
    }

    public static string Intent(WorkflowState state)
    {
        var rel = RelativePath(state.RepoRoot, state.Intent.Path);
        var (systemName, contextDir) = ResolveSystem(state);
        var context = FindContextFiles(state, contextDir);

        var b = new StringBuilder();
        b.AppendLine(CultureInfo.InvariantCulture, $"# The intent for change {state.Plan.Change}");
        b.AppendLine();
        b.AppendLine(CultureInfo.InvariantCulture, $"Write it to `{rel}` in {state.RepoRoot}. Read first: {(context.Count == 0 ? "no context files exist" : string.Join(", ", context.Select(c => $"`{c}`")))}.");
        b.AppendLine();
        b.AppendLine("The file starts on line 1 with a fenced `jsonc` front matter block:");
        b.AppendLine();
        b.AppendLine("```jsonc");
        b.AppendLine(CultureInfo.InvariantCulture, $"{{ \"title\": \"<short title>\", \"system\": \"{systemName}\", \"author\": \"<name and role>\", \"date\": \"<YYYY-MM-DD>\", \"status\": \"draft\", \"scope\": \"{state.Plan.Scope}\" }}");
        b.AppendLine("```");
        b.AppendLine();
        var headings = string.Join(", ", IntentReader.RequiredHeadings.Select(h => $"`{h}`"));
        b.AppendLine(CultureInfo.InvariantCulture, $"Then include these headings in order, each with content: `# Intent: <title>`, {headings}.");
        b.AppendLine();
        b.AppendLine("Edit no other file and do not commit: the file is committed for you when you end your turn.");
        return b.ToString();
    }

    public static string Spec(WorkflowState state)
    {
        var specRel = RelativePath(state.RepoRoot, state.Spec.Path);
        var intentRel = RelativePath(state.RepoRoot, state.Intent.Path);
        var (systemName, _) = ResolveSystem(state);
        var b = new StringBuilder();
        b.AppendLine(CultureInfo.InvariantCulture, $"# The spec for change {state.Plan.Change}");
        b.AppendLine();
        b.AppendLine(CultureInfo.InvariantCulture, $"Write it to `{specRel}` in {state.RepoRoot}, from the accepted intent `{intentRel}`.");
        b.AppendLine();
        b.AppendLine("The file starts on line 1 with a fenced `jsonc` front matter block:");
        b.AppendLine();
        b.AppendLine("```jsonc");
        b.AppendLine(CultureInfo.InvariantCulture, $"{{ \"layout\": 2, \"title\": \"<intent title>\", \"system\": \"{systemName}\", \"date\": \"<YYYY-MM-DD>\", \"status\": \"draft\" }}");
        b.AppendLine("```");
        b.AppendLine();
        b.AppendLine("Then `# Spec: <title>` and `## Requirements` with one fenced `gherkin` block: a `Feature:`, one `Rule:` per requirement tagged `@R<n>` and at least one `@from:<source>`, and scenarios tagged `@R<n>.<m>`.");
        b.AppendLine();
        b.AppendLine("Edit no other file and do not commit: the file is committed for you when you end your turn.");
        return b.ToString();
    }

    public static string Plan(WorkflowState state)
    {
        var planRel = RelativePath(state.RepoRoot, state.PlanDoc.Path);
        var specRel = RelativePath(state.RepoRoot, state.Spec.Path);
        var (systemName, _) = ResolveSystem(state);
        var b = new StringBuilder();
        b.AppendLine(CultureInfo.InvariantCulture, $"# The plan for change {state.Plan.Change}");
        b.AppendLine();
        b.AppendLine(CultureInfo.InvariantCulture, $"Write it to `{planRel}` in {state.RepoRoot}, from the accepted spec `{specRel}`.");
        b.AppendLine();
        b.AppendLine("The file starts on line 1 with a fenced `jsonc` front matter block:");
        b.AppendLine();
        b.AppendLine("```jsonc");
        b.AppendLine(CultureInfo.InvariantCulture, $"{{ \"layout\": 2, \"system\": \"{systemName}\", \"date\": \"<YYYY-MM-DD>\", \"status\": \"draft\" }}");
        b.AppendLine("```");
        b.AppendLine();
        b.AppendLine("Define `## Tasks` with `### T<n>: <name>` headings, each followed by a fenced `jsonc` fields block (`id`, `repo`, `depends_on`, `covers`, `test`) and `#### Change` / `#### Tests` sections.");
        b.AppendLine();
        b.AppendLine("Edit no other file and do not commit: the file is committed for you when you end your turn.");
        return b.ToString();
    }

    private static (string SystemName, string? ContextDir) ResolveSystem(WorkflowState state)
    {
        var rel = RelativePath(state.RepoRoot, state.ChangeFolder).Trim('/');
        var parts = rel.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 3 &&
            parts[0].Equals("intent", StringComparison.OrdinalIgnoreCase) &&
            !parts[1].Equals("hooks", StringComparison.OrdinalIgnoreCase))
        {
            var system = parts[1];
            var contextDir = string.IsNullOrEmpty(state.RepoRoot)
                ? Path.Combine("intent", system, "context")
                : Path.Combine(state.RepoRoot, "intent", system, "context");
            return (system, contextDir);
        }

        return (state.Plan.Scope, null);
    }

    private static List<string> FindContextFiles(WorkflowState state, string? systemContextDir)
    {
        var files = new List<string>();
        if (systemContextDir is not null && Directory.Exists(systemContextDir))
        {
            files.AddRange(Directory.GetFiles(systemContextDir, "*.md"));
        }
        else if (Directory.Exists(state.ChangeFolder))
        {
            files.AddRange(Directory.GetFiles(state.ChangeFolder, "context*.md"));
        }

        return files
            .Select(f => RelativePath(state.RepoRoot, f))
            .OrderBy(f => f, StringComparer.Ordinal)
            .ToList();
    }

    public static string Review(WorkflowState state)
    {
        var reviewPath = Path.Combine(state.ChangeFolder, "build", "review.md");
        var reviewRel = RelativePath(state.RepoRoot, reviewPath);
        var nextNum = state.Ledger.WorkflowReviews.Count + 1;
        var shortHead = WorkflowEngine.Short(state.EffectiveCodeHead);
        var commitSummary = state.ChangeState?.Apps is { Count: > 0 } apps
            ? string.Join(", ", apps.Where(kv => !string.IsNullOrEmpty(kv.Value.Head)).Select(kv => $"`{kv.Key}`: `{WorkflowEngine.Short(kv.Value.Head!)}`"))
            : $"head `{shortHead}`";

        var b = new StringBuilder();
        b.AppendLine(CultureInfo.InvariantCulture, $"# Review for change {state.Plan.Change} (Review {nextNum})");
        b.AppendLine();
        b.AppendLine(CultureInfo.InvariantCulture, $"Write the review section to `{reviewRel}` in {state.RepoRoot} ({commitSummary}).");
        b.AppendLine();
        b.AppendLine(nextNum == 1
            ? "Start a new file on line 1 with a fenced `jsonc` front matter block `{ \"layout\": 2 }`, then `# Review findings`, then `## Review 1` with a fenced `jsonc` header (`review`, `reviewed_at`, `commits`) and `### F<n>` findings (`id`, `severity`, `concern`, `file`, `line`, plus `rule` for every `convention` finding)."
            : "Keep the earlier reviews in the file unchanged and append `## Review " + nextNum + "` at the end, with a fenced `jsonc` header (`review`, `reviewed_at`, `commits`) and `### F<n>` findings (`id`, `severity`, `concern`, `file`, `line`, plus `rule` for every `convention` finding).");
        b.AppendLine();
        b.AppendLine("Edit no product code and do not commit: `build/review.md` is validated and committed for you when you end your turn.");
        return b.ToString();
    }

    public static string Fix(WorkflowState state)
    {
        var intentRel = RelativePath(state.RepoRoot, state.Intent.Path);
        var specRel = RelativePath(state.RepoRoot, state.Spec.Path);
        var planRel = RelativePath(state.RepoRoot, state.PlanDoc.Path);

        var b = new StringBuilder();
        b.AppendLine(CultureInfo.InvariantCulture, $"# Light-track fix for change {state.Plan.Change}");
        b.AppendLine();
        b.AppendLine(CultureInfo.InvariantCulture, $"Write all three change documents in {state.RepoRoot}: `{intentRel}`, `{specRel}`, and `{planRel}`.");
        b.AppendLine();
        b.AppendLine("Light-track boundary: one repository, no business rule changes, at most 3 tasks, and 1 new behavior per task.");
        b.AppendLine("Use fenced `jsonc` front matter on line 1 (`status: \"draft\"`, `scope: \"" + state.Plan.Scope + "\"`, `layout: 2` on spec and plan).");
        b.AppendLine();
        b.AppendLine("Edit no product code and do not commit: all three documents are validated, pinned, and committed for you when you end your turn.");
        return b.ToString();
    }

    public static string LoadRoleProcedure(string? skillsRoot, string role)
    {
        if (!string.IsNullOrWhiteSpace(skillsRoot))
        {
            var path = Path.Combine(skillsRoot, role, "procedure.md");
            if (File.Exists(path))
            {
                return StripAnyLeadingFrontMatter(File.ReadAllText(path));
            }
        }

        // Load embedded skills/<role>/procedure.md resource; fail loudly if missing.
        var asm = typeof(WorkflowBriefs).Assembly;
        var suffix = $".skills.{role}.procedure.md";
        var resName = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
        if (resName is not null)
        {
            using var stream = asm.GetManifestResourceStream(resName);
            if (stream is not null)
            {
                using var reader = new StreamReader(stream);
                return StripAnyLeadingFrontMatter(reader.ReadToEnd());
            }
        }

        throw new InvalidOperationException($"Embedded role procedure not found for role '{role}' (expected resource ending with '{suffix}').");
    }

    public static string TruncateIfNeeded(string text, int maxChars = MaxInjectedChars) =>
        TextTruncator.TruncateMiddle(text, maxChars);

    private static string StripAnyLeadingFrontMatter(string raw)
    {
        var text = raw.Replace("\r\n", "\n");
        if (text.StartsWith("---\n", StringComparison.Ordinal))
        {
            var end = text.IndexOf("\n---\n", 4, StringComparison.Ordinal);
            if (end > 0)
            {
                text = text[(end + 5)..];
            }
        }

        return text.Trim();
    }

    private static string RelativePath(string root, string full) =>
        string.IsNullOrEmpty(root) ? full.Replace('\\', '/') : Path.GetRelativePath(root, full).Replace('\\', '/');

    private static void AppendPaths(StringBuilder b, string label, IReadOnlyList<string>? paths)
    {
        if (paths is { Count: > 0 })
        {
            b.AppendLine(CultureInfo.InvariantCulture, $"{label}: {string.Join(", ", paths.Select(p => $"`{p}`"))}");
        }
    }
}
