using System.Text;
using System.Text.Json.Nodes;
using Hoshin.Workflow.Changes;
using Hoshin.Workflow.Common;
using Hoshin.Workflow.Documents;
using Hoshin.Workflow.Engine;
using Hoshin.Workflow.Git;
using Hoshin.Workflows.Activities;
using Hoshin.Workflows.Git;
using Microsoft.Extensions.Logging;
using Shokunin.Statecharts.Runtime;

namespace Hoshin.Workflows.Steps;

/// <summary>
/// The judge after the draft run. It validates the three documents the run wrote in the master working tree, with the checks
/// <c>DocumentCommitter.CommitDocument</c> runs minus its ledger writes, and commits them in one commit on the master branch.
/// A checkout on another branch throws, which <see cref="JudgeDraftStep"/> turns into <c>step.error</c>: nothing is read or committed there.
/// </summary>
public sealed class DraftJudge(
    ChangeGit git,
    IGitQuery query,
    IGitStatus status,
    IGitBranches branches,
    IntentReader intentReader,
    SpecReader specReader,
    PlanReader planReader,
    CrossChecker crossChecker)
{
    private static readonly string[] Documents = ["intent.md", "spec.md", "plan.md"];
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// Raises <c>draft.drafted</c> once the documents are valid and committed (a second run with nothing new to commit raises it again, with no new commit),
    /// or <c>draft.invalid</c> with every problem found. Both carry <c>judgedKey</c>, the run key the entity currently holds.
    /// </summary>
    public ActivityResult Judge(ActivityContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var master = ctx.Str("masterRepo");
        var branch = ctx.Str("masterBranch");
        var dir = ctx.Str("changeDir").Replace('\\', '/').TrimEnd('/');
        var current = git.CurrentBranch(master);
        if (!string.Equals(current, branch, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"{master} is on {(current is null ? "a detached HEAD" : $"branch '{current}'")}, not the master branch '{branch}'; refusing to judge the draft.");
        }

        var judgedKey = ctx.Obj("run")?["key"] is JsonValue v && v.TryGetValue<string>(out var key) ? key : null;
        var paths = Documents.Select(d => $"{dir}/{d}").ToList();
        var problems = Check(ctx, master, dir, paths);
        if (problems.Count > 0)
        {
            return Outcome("draft.invalid", problems, judgedKey);
        }

        var committed = paths.All(p => git.BlobAt(master, branch, p) is not null && !status.DiffersFromHead(master, p));
        if (!committed)
        {
            var commit = git.Commit(master, branch, paths, [$"docs({ctx.EntityId}): draft intent, spec and plan", "Generated-By: hoshin"]);
            if (!commit.Ok)
            {
                throw new InvalidOperationException($"could not commit the draft in {master}: {commit.Error}");
            }
        }

        return Outcome("draft.drafted", [], judgedKey);
    }

    private List<string> Check(ActivityContext ctx, string master, string dir, List<string> paths)
    {
        var problems = new List<Problem>();
        var system = ctx.OptStr("system");
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            var full = Path.Combine(master, path);
            if (!File.Exists(full))
            {
                problems.Add(new Problem(path, 1, "the draft did not write this document"));
                continue;
            }

            texts[path] = ReadAndAutoWrap(full);
        }

        if (texts.Count == Documents.Length)
        {
            var (intentPath, specPath, planPath) = (paths[0], paths[1], paths[2]);
            problems.AddRange(intentReader.Check(texts[intentPath], intentPath, system));
            var specRead = CheckSpec(texts[specPath], specPath, problems);
            CheckPlan(ctx, texts[planPath], planPath, specRead, specPath, problems);
        }

        problems.AddRange(StrayFiles(master, dir, paths).Select(p => new Problem(p, 1, "this file is not one of the three documents and would stay uncommitted: move or delete it")));
        return [.. problems.Select(p => $"{p.File}:{p.Line}: {p.Message}")];
    }

    private SpecReadResult? CheckSpec(string text, string file, List<Problem> problems)
    {
        if (FrontMatterCheck.Check(Doc.Split(text), file) is { } shape)
        {
            problems.Add(shape);
            return null;
        }

        try
        {
            var read = specReader.Read(text, file);
            problems.AddRange(read.Problems);
            problems.AddRange(read.Document.Requirements
                .Where(r => r.From.Count == 0 && !string.IsNullOrEmpty(r.Id))
                .Select(r => new Problem(file, r.Line, $"requirement {r.Id} has no @from:<source> tag")));
            return read;
        }
        catch (CouldNotRunException e)
        {
            problems.Add(new Problem(file, 1, e.Message));
            return null;
        }
    }

    private void CheckPlan(ActivityContext ctx, string text, string file, SpecReadResult? spec, string specFile, List<Problem> problems)
    {
        if (FrontMatterCheck.Check(Doc.Split(text), file) is { } shape)
        {
            problems.Add(shape);
            return;
        }

        try
        {
            var read = planReader.Read(text, file, null, ctx.OptStr("system"));
            var found = new List<Problem>(read.Problems);
            if (spec is { Problems.Count: 0 })
            {
                found.AddRange(crossChecker.CheckChange([new ChangeDoc(specFile, spec), new ChangeDoc(file, read)]));
            }

            if (found.Count == 0)
            {
                found.AddRange(BaseProblems(ctx, file, read));
            }

            problems.AddRange(found);
        }
        catch (CouldNotRunException e)
        {
            problems.Add(new Problem(file, 1, e.Message));
        }
    }

    /// <summary>The plan's paths against the product repository's base branch, and its path classes against each task's kind. The light track has one product repository.</summary>
    private List<Problem> BaseProblems(ActivityContext ctx, string file, PlanReadResult read)
    {
        var repo = ctx.Str("repo");
        var baseBranch = ctx.Str("base");
        var revision = branches.BaseRevision(repo, baseBranch);
        var problems = new List<Problem>();
        foreach (var task in read.Document.Tasks)
        {
            var messages = PlanPathRules.KindProblems(task, WorkflowPlan.DefaultTestPatterns, PlanPathRules.DefaultDocPatterns);
            if (revision is null)
            {
                messages.Add($"task {task.Id}: the base branch {baseBranch} of {repo} can't be read, so its paths can't be checked: fetch it");
            }
            else
            {
                messages.AddRange(PlanPathRules.BaseProblems(task, baseBranch, p => query.ExistsAt(repo, revision, p), p => status.IsIgnored(repo, p)));
            }

            problems.AddRange(messages.Select(m => new Problem(file, task.Line, m)));
        }

        return problems;
    }

    /// <summary>Files under the change folder, other than the three documents, that git does not already carry unchanged. Ignored files are not strays.</summary>
    private List<string> StrayFiles(string master, string dir, List<string> documents)
    {
        var folder = Path.Combine(master, dir);
        if (!Directory.Exists(folder))
        {
            return [];
        }

        var strays = new List<string>();
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(master, file).Replace('\\', '/');
            if (documents.Contains(relative, StringComparer.Ordinal) || status.IsIgnored(master, relative))
            {
                continue;
            }

            if (status.BlobId(master, "HEAD", relative) is null || status.DiffersFromHead(master, relative))
            {
                strays.Add(relative);
            }
        }

        return strays;
    }

    private static string ReadAndAutoWrap(string path)
    {
        var text = File.ReadAllText(path);
        var wrapped = BareFrontMatterWrapper.TryAutoWrap(text);
        if (wrapped is null)
        {
            return text;
        }

        File.WriteAllText(path, wrapped, Utf8NoBom);
        return wrapped;
    }

    private static ActivityResult Outcome(string evt, IEnumerable<string> problems, string? judgedKey) =>
        ActivityResult.Raise(evt, new JsonObject
        {
            ["problems"] = new JsonArray([.. problems.Select(p => (JsonNode?)JsonValue.Create(p))]),
            ["judgedKey"] = judgedKey,
        });
}

/// <summary>The activity (<c>judge-draft</c>) the chart's <c>judgeDraft</c> state runs after the draft Kata run reports done. The decisions are <see cref="DraftJudge"/>'s.</summary>
public sealed class JudgeDraftStep(ILogger<JudgeDraftStep> logger, IEntityStore entities, DraftJudge judge) : ActivityStep(logger, entities)
{
    /// <summary>The activity id the chart's <c>judgeDraft</c> state names.</summary>
    public const string Id = "judge-draft";

    /// <inheritdoc />
    protected override Task<ActivityResult> Run(ActivityContext ctx, CancellationToken ct) => Task.FromResult(judge.Judge(ctx));
}
