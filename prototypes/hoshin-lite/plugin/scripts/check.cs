#!/usr/bin/env dotnet
// hoshin-lite check: reads a change folder's intent.md, spec.md and (optional) plan.md and reports every place
// where a document does not have the shape the skills promise. It decides nothing and blocks nothing: the agent
// runs it on its own work, and CI runs the same script on the pull request.
//
//   dotnet check.cs <change folder> [--tests <dir>]... [--root <dir> | --root <repo>=<dir>]...
//
// With --tests, it also checks the link between the spec and the tests: every scenario of the spec is named by a
// test as <change>/<scenario ID> (for example greet-by-name/R1.1), and no test names a scenario the spec lacks.
// With --root, plan paths are also checked against that checkout's working tree.
// Exit 0: no problems. Exit 1: problems, one per line as <file>:<line>: <message>. Exit 2: usage error.
#:package Gherkin@43.0.0
#:property EnableNETAnalyzers=false

using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Gherkin;
using Gherkin.Ast;

return Cli.Run(args);

internal sealed record Problem(string File, int Line, string Message);

internal sealed record Fence(int Open, int Close, char Char, int Length, string Info);

internal static class Cli
{
    public static int Run(string[] args)
    {
        string? folder = null;
        var roots = new Dictionary<string, string>(StringComparer.Ordinal);
        string? defaultRoot = null;
        var testRoots = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--root" && i + 1 < args.Length)
            {
                var value = args[++i];
                var eq = value.IndexOf('=');
                if (eq > 0)
                {
                    roots[value[..eq]] = Path.GetFullPath(value[(eq + 1)..]);
                }
                else
                {
                    defaultRoot = Path.GetFullPath(value);
                }
            }
            else if (args[i] == "--tests" && i + 1 < args.Length)
            {
                testRoots.Add(Path.GetFullPath(args[++i]));
            }
            else if (args[i] is "-h" or "--help")
            {
                Console.WriteLine("usage: dotnet check.cs <change folder> [--tests <dir>]... [--root <dir> | --root <repo>=<dir>]...");
                return 0;
            }
            else if (folder is null && !args[i].StartsWith('-'))
            {
                folder = args[i];
            }
            else
            {
                Console.Error.WriteLine($"hoshin-lite check: unexpected argument {args[i]}");
                return 2;
            }
        }

        if (folder is null || !Directory.Exists(folder))
        {
            Console.Error.WriteLine(folder is null
                ? "usage: dotnet check.cs <change folder> [--tests <dir>]... [--root <dir> | --root <repo>=<dir>]..."
                : $"hoshin-lite check: {folder} is not a folder");
            return 2;
        }

        var found = new[] { "intent.md", "spec.md", "plan.md" }.Where(n => File.Exists(Path.Combine(folder, n))).ToList();
        if (found.Count == 0)
        {
            Console.Error.WriteLine($"hoshin-lite check: {folder} holds no intent.md, spec.md or plan.md");
            return 2;
        }

        var problems = new List<Problem>();
        string Show(string name) => Path.GetRelativePath(Directory.GetCurrentDirectory(), Path.Combine(folder, name)).Replace('\\', '/');

        IntentFacts? intent = null;
        SpecFacts? spec = null;
        PlanFacts? plan = null;
        if (found.Contains("intent.md"))
        {
            intent = IntentCheck.Run(Read(folder, "intent.md"), Show("intent.md"), problems);
        }

        if (found.Contains("spec.md"))
        {
            spec = SpecCheck.Run(Read(folder, "spec.md"), Show("spec.md"), intent, problems);
        }

        if (found.Contains("plan.md"))
        {
            plan = PlanCheck.Run(Read(folder, "plan.md"), Show("plan.md"), problems);
            CrossCheck.Run(plan, spec, problems);
            if (defaultRoot is not null || roots.Count > 0)
            {
                RepoCheck.Run(plan, defaultRoot, roots, problems);
            }
        }

        if (testRoots.Count > 0)
        {
            if (spec is null)
            {
                problems.Add(new Problem(Show("spec.md"), 1, "--tests needs the change's spec.md, and there is none"));
            }
            else
            {
                TraceCheck.Run(spec, Path.GetFileName(Path.GetFullPath(folder).TrimEnd('/', '\\')), testRoots, problems);
            }
        }

        var order = new List<string> { Show("intent.md"), Show("spec.md"), Show("plan.md") };
        foreach (var p in problems.OrderBy(p => order.IndexOf(p.File) is var o && o < 0 ? order.Count : o).ThenBy(p => p.File, StringComparer.Ordinal).ThenBy(p => p.Line))
        {
            Console.WriteLine($"{p.File}:{p.Line}: {p.Message}");
        }

        Console.WriteLine(problems.Count == 0
            ? $"hoshin-lite check: {string.Join(", ", found)} read with no problems{(testRoots.Count > 0 ? ", and every scenario is named by a test" : "")}"
            : $"hoshin-lite check: {problems.Count} problem{(problems.Count == 1 ? "" : "s")}");
        return problems.Count == 0 ? 0 : 1;
    }

    private static string Read(string folder, string name) => File.ReadAllText(Path.Combine(folder, name));
}

/// <summary>A markdown document split into lines, with its fenced blocks found as CommonMark finds them.</summary>
internal sealed partial class Doc
{
    public string[] Lines { get; }
    public List<Fence> Fences { get; } = [];
    public bool[] Fenced { get; }

    [GeneratedRegex(@"^ {0,3}(`{3,}|~{3,})\s*([^\s`]*)")]
    private static partial Regex FenceOpen();

    [GeneratedRegex(@"^#{1,6} ")]
    private static partial Regex AtxHeading();

    [GeneratedRegex(@"`[^`]*`")]
    private static partial Regex InlineCode();

    [GeneratedRegex(@"<[a-z][^>]*>")]
    private static partial Regex Placeholder();

    public Doc(string text)
    {
        Lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        Fenced = new bool[Lines.Length];
        for (var i = 0; i < Lines.Length; i++)
        {
            var m = FenceOpen().Match(Lines[i]);
            if (!m.Success)
            {
                continue;
            }

            var marker = m.Groups[1].Value;
            var closer = new Regex($"^ {{0,3}}{Regex.Escape(marker[0].ToString())}{{{marker.Length},}}\\s*$");
            var close = -1;
            for (var j = i + 1; j < Lines.Length; j++)
            {
                if (closer.IsMatch(Lines[j]))
                {
                    close = j;
                    break;
                }
            }

            Fences.Add(new Fence(i, close, marker[0], marker.Length, m.Groups[2].Value));
            var end = close < 0 ? Lines.Length - 1 : close;
            for (var j = i; j <= end; j++)
            {
                Fenced[j] = true;
            }

            i = end;
        }
    }

    public bool IsHeading(int i) => !Fenced[i] && AtxHeading().IsMatch(Lines[i]);

    public int Find(Func<int, bool> match, int from = 0, int to = -1)
    {
        to = to < 0 ? Lines.Length : to;
        for (var i = from; i < to; i++)
        {
            if (match(i))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>The index of the next heading matching <paramref name="re"/> in [from, to), or <paramref name="to"/>.</summary>
    public int NextHeading(int from, int to, Regex re)
    {
        var at = Find(i => IsHeading(i) && re.IsMatch(Lines[i]), from, to);
        return at < 0 ? to : at;
    }

    public Fence? FieldsBlock(int from, int to) =>
        Fences.FirstOrDefault(f => f.Open >= from && f.Open < to && IsJson(f.Info));

    public string Text(Fence f) => string.Join('\n', Lines[(f.Open + 1)..(f.Close < 0 ? Lines.Length : f.Close)]);

    public static bool IsJson(string info) =>
        info.Equals("jsonc", StringComparison.OrdinalIgnoreCase) || info.Equals("json", StringComparison.OrdinalIgnoreCase);

    public void ReportUnclosed(string file, List<Problem> problems)
    {
        foreach (var f in Fences.Where(f => f.Close < 0))
        {
            problems.Add(new Problem(file, f.Open + 1, "this fenced block is never closed, so everything after it reads as code"));
        }
    }

    public void ReportPlaceholders(string file, List<Problem> problems)
    {
        var at = Find(i => !Fenced[i] && Placeholder().IsMatch(InlineCode().Replace(Lines[i], "")));
        if (at >= 0)
        {
            problems.Add(new Problem(file, at + 1, $"a template placeholder is still there: {Lines[at].Trim()}"));
        }
    }

    public int HeadingLine(string exact) => Find(i => IsHeading(i) && Lines[i].TrimEnd() == exact);

    /// <summary>The line-1 jsonc front matter, or null with a problem reported.</summary>
    public JsonElement? FrontMatter(string file, List<Problem> problems, bool layout2)
    {
        if (Lines.Length > 0 && Lines[0].Trim() == "---")
        {
            problems.Add(new Problem(file, 1, "front matter is YAML; put it in a ```jsonc block on line 1"));
            return null;
        }

        var fence = Fences.FirstOrDefault(f => f.Open == 0 && IsJson(f.Info));
        if (fence is null)
        {
            problems.Add(new Problem(file, 1, "line 1 does not open a ```jsonc front matter block"));
            return null;
        }

        if (fence.Close < 0)
        {
            return null;
        }

        if (!Json.TryParse(Text(fence), out var data, out var error))
        {
            problems.Add(new Problem(file, 2, $"front matter is not valid JSONC: {error}"));
            return null;
        }

        if (data.ValueKind != JsonValueKind.Object)
        {
            problems.Add(new Problem(file, 2, "front matter is not a set of fields"));
            return null;
        }

        if (layout2)
        {
            if (!data.TryGetProperty("layout", out var layout))
            {
                problems.Add(new Problem(file, 2, "front matter lacks \"layout\": 2"));
            }
            else if (layout.ValueKind != JsonValueKind.Number || !layout.TryGetInt32(out var n) || n != 2)
            {
                problems.Add(new Problem(file, 2, $"layout is {layout.GetRawText()}, not 2"));
            }
        }

        return data;
    }
}

internal static class Json
{
    private static readonly JsonDocumentOptions Options = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static bool TryParse(string text, out JsonElement value, out string error)
    {
        try
        {
            using var doc = JsonDocument.Parse(text, Options);
            value = doc.RootElement.Clone();
            error = "";
            return true;
        }
        catch (JsonException e)
        {
            value = default;
            error = e.Message;
            return false;
        }
    }

    public static string? String(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public static List<string> Strings(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList()
            : [];
}

internal sealed record IntentFacts(HashSet<string> Decisions);

internal static partial class IntentCheck
{
    public static readonly string[] Sections =
    [
        "## Problem",
        "## Proposed outcome",
        "## Affected users and systems",
        "## Constraints",
        "## Decisions",
        "## Open questions",
    ];

    private static readonly string[] Fields = ["title", "system", "author", "date", "status", "scope"];
    private static readonly string[] Statuses = ["draft", "accepted", "rejected"];

    [GeneratedRegex(@"^#{1,2} ")]
    private static partial Regex TopHeading();

    [GeneratedRegex(@"(?<![\w-])D([0-9]+)(?!\w)")]
    private static partial Regex DecisionId();

    public static IntentFacts Run(string text, string file, List<Problem> problems)
    {
        var doc = new Doc(text);
        doc.ReportUnclosed(file, problems);
        if (doc.FrontMatter(file, problems, layout2: false) is { } front)
        {
            foreach (var field in Fields.Where(f => string.IsNullOrWhiteSpace(Json.String(front, f))))
            {
                problems.Add(new Problem(file, 2, $"front matter lacks {field}"));
            }

            if (Json.String(front, "status") is { } status && !Statuses.Contains(status))
            {
                problems.Add(new Problem(file, 2, $"status is {status}, not draft, accepted or rejected"));
            }
        }

        if (doc.Find(i => doc.IsHeading(i) && doc.Lines[i].StartsWith("# Intent: ", StringComparison.Ordinal)) < 0)
        {
            problems.Add(new Problem(file, 1, "there is no `# Intent: <title>` heading"));
        }

        var decisions = new HashSet<string>(StringComparer.Ordinal);
        var last = -1;
        foreach (var section in Sections)
        {
            var at = doc.HeadingLine(section);
            if (at < 0)
            {
                problems.Add(new Problem(file, Math.Max(last, 0) + 1, $"section `{section}` is missing"));
                continue;
            }

            if (at < last)
            {
                problems.Add(new Problem(file, at + 1, $"section `{section}` is out of order"));
            }

            var end = doc.NextHeading(at + 1, doc.Lines.Length, TopHeading());
            if (doc.Lines[(at + 1)..end].All(string.IsNullOrWhiteSpace))
            {
                problems.Add(new Problem(file, at + 1, $"section `{section}` is empty"));
            }

            if (section == "## Decisions")
            {
                foreach (var line in doc.Lines[(at + 1)..end])
                {
                    foreach (Match m in DecisionId().Matches(line))
                    {
                        decisions.Add(m.Value);
                    }
                }
            }

            last = Math.Max(last, at);
        }

        doc.ReportPlaceholders(file, problems);
        return new IntentFacts(decisions);
    }
}

internal sealed record ScenarioFacts(string Id, int Line);

internal sealed record RequirementFacts(string Id, List<ScenarioFacts> Scenarios, int Line);

internal sealed record SpecFacts(string File, List<RequirementFacts> Requirements)
{
    public HashSet<string> Ids() =>
        Requirements.SelectMany(r => r.Scenarios.Select(s => s.Id).Prepend(r.Id)).Where(id => id.Length > 0).ToHashSet(StringComparer.Ordinal);
}

internal static partial class SpecCheck
{
    [GeneratedRegex(@"^@R[0-9]+$")]
    private static partial Regex RuleTag();

    [GeneratedRegex(@"^@R([0-9]+)\.[0-9]+$")]
    private static partial Regex ScenarioTag();

    [GeneratedRegex(@"^@from:(\S+)$")]
    private static partial Regex FromTag();

    [GeneratedRegex(@"^D[0-9]+$")]
    private static partial Regex DecisionSource();

    [GeneratedRegex(@"(?<![\w@])@R([0-9]+(?:\.[0-9]+)?)(?!\w)")]
    private static partial Regex TagInLine();

    [GeneratedRegex(@"<([^<>\s][^<>]*)>")]
    private static partial Regex OutlineParameter();

    [GeneratedRegex(@"^\(\d+:\d+\):\s*")]
    private static partial Regex GherkinLocation();

    public static SpecFacts Run(string text, string file, IntentFacts? intent, List<Problem> problems)
    {
        var doc = new Doc(text);
        var facts = new SpecFacts(file, []);
        doc.ReportUnclosed(file, problems);
        doc.FrontMatter(file, problems, layout2: true);
        if (doc.Find(i => doc.IsHeading(i) && doc.Lines[i].StartsWith("# Spec: ", StringComparison.Ordinal)) < 0)
        {
            problems.Add(new Problem(file, 1, "there is no `# Spec: <title>` heading"));
        }

        if (doc.HeadingLine("## Requirements") < 0)
        {
            problems.Add(new Problem(file, 1, "section `## Requirements` is missing"));
        }

        doc.ReportPlaceholders(file, problems);

        var block = doc.Fences.FirstOrDefault(f => f.Info.Equals("gherkin", StringComparison.OrdinalIgnoreCase));
        if (block is null)
        {
            problems.Add(new Problem(file, 1, "no ```gherkin requirements block found"));
            return facts;
        }

        int At(long line) => block.Open + 1 + (int)line;
        GherkinDocument parsed;
        try
        {
            parsed = new Parser().Parse(new StringReader(doc.Text(block)));
        }
        catch (CompositeParserException e)
        {
            foreach (var error in e.Errors)
            {
                problems.Add(new Problem(file, error.Location is { } l ? At(l.Line) : At(1), $"gherkin: {GherkinLocation().Replace(error.Message, "")}"));
            }

            return facts;
        }
        catch (ParserException e)
        {
            problems.Add(new Problem(file, e.Location is { } l ? At(l.Line) : At(1), $"gherkin: {GherkinLocation().Replace(e.Message, "")}"));
            return facts;
        }

        if (parsed.Feature is null)
        {
            problems.Add(new Problem(file, block.Open + 1, "the requirements block has no Feature"));
            return facts;
        }

        var reported = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var child in parsed.Feature.Children)
        {
            if (child is Scenario loose)
            {
                var tag = loose.Tags.Select(t => t.Name).FirstOrDefault(n => RuleTag().IsMatch(n) || ScenarioTag().IsMatch(n));
                problems.Add(new Problem(file, At(loose.Location.Line), tag is null
                    ? $"scenario \"{loose.Name}\" sits under no Rule"
                    : $"scenario {tag[1..]} sits under no Rule"));
                foreach (var t in loose.Tags.Select(t => t.Name).Where(n => RuleTag().IsMatch(n) || ScenarioTag().IsMatch(n)))
                {
                    reported.Add(t[1..]);
                }

                continue;
            }

            if (child is not Rule rule)
            {
                continue;
            }

            var tags = rule.Tags.Select(t => t.Name).ToList();
            var ids = tags.Where(n => RuleTag().IsMatch(n)).Select(n => n[1..]).ToList();
            var id = ids.FirstOrDefault() ?? "";
            var requirement = new RequirementFacts(id, [], At(rule.Location.Line));
            facts.Requirements.Add(requirement);
            var name = id.Length > 0 ? $"requirement {id}" : $"requirement \"{rule.Name}\"";

            if (ids.Count == 0)
            {
                problems.Add(new Problem(file, requirement.Line, $"{name} has no @R<n> tag"));
            }
            else if (ids.Count > 1)
            {
                problems.Add(new Problem(file, requirement.Line, $"requirement carries more than one ID: {string.Join(", ", ids)}"));
            }

            if (id.Length > 0 && !seen.Add(id))
            {
                problems.Add(new Problem(file, requirement.Line, $"requirement ID {id} is used twice"));
            }

            var sources = tags.Select(n => FromTag().Match(n)).Where(m => m.Success).Select(m => m.Groups[1].Value).ToList();
            if (sources.Count == 0)
            {
                problems.Add(new Problem(file, requirement.Line, $"{name} has no @from:<source> tag tracing it to the intent"));
            }

            if (intent is not null)
            {
                foreach (var d in sources.Where(s => DecisionSource().IsMatch(s) && !intent.Decisions.Contains(s)))
                {
                    problems.Add(new Problem(file, requirement.Line, $"{name} cites @from:{d}, but the intent's Decisions record no {d}"));
                }
            }

            foreach (var sc in rule.Children.OfType<Scenario>())
            {
                var scIds = sc.Tags.Select(t => t.Name).Where(n => ScenarioTag().IsMatch(n)).Select(n => n[1..]).ToList();
                var line = At(sc.Location.Line);
                if (scIds.Count == 0)
                {
                    problems.Add(new Problem(file, line, $"scenario \"{sc.Name}\" has no @R<n>.<m> tag"));
                    requirement.Scenarios.Add(new ScenarioFacts("", line));
                    continue;
                }

                var scId = scIds[0];
                requirement.Scenarios.Add(new ScenarioFacts(scId, line));
                if (scIds.Count > 1)
                {
                    problems.Add(new Problem(file, line, $"scenario carries more than one ID: {string.Join(", ", scIds)}"));
                }

                var owner = "R" + ScenarioTag().Match("@" + scId).Groups[1].Value;
                if (id.Length > 0 && owner != id)
                {
                    problems.Add(new Problem(file, line, $"scenario {scId} sits under requirement {id}"));
                }

                if (!seen.Add(scId))
                {
                    problems.Add(new Problem(file, line, $"scenario ID {scId} is used twice"));
                }

                var listed = sc.Examples.FirstOrDefault()?.TableHeader?.Cells.Select(c => c.Value).ToHashSet() ?? [];
                var outline = sc.Examples.Any() || sc.Keyword.Trim() is "Scenario Outline" or "Scenario Template";
                if (outline)
                {
                    var used = sc.Steps.SelectMany(s => OutlineParameter().Matches(s.Text).Select(m => m.Groups[1].Value)).Distinct();
                    foreach (var p in used.Where(p => !listed.Contains(p)))
                    {
                        problems.Add(new Problem(file, line, $"scenario {scId} uses <{p}> but its examples lack it"));
                    }
                }
            }

            if (requirement.Scenarios.Count == 0)
            {
                problems.Add(new Problem(file, requirement.Line, $"{name} has no scenario"));
            }
        }

        if (facts.Requirements.Count == 0)
        {
            problems.Add(new Problem(file, block.Open + 1, "the requirements block holds no Rule"));
        }

        var known = facts.Ids();
        known.UnionWith(reported);
        for (var i = 0; i < doc.Lines.Length; i++)
        {
            foreach (var id in TagInLine().Matches(doc.Lines[i]).Select(m => "R" + m.Groups[1].Value).Distinct())
            {
                if (!known.Contains(id))
                {
                    var what = id.Contains('.') ? "scenario" : "requirement";
                    problems.Add(new Problem(file, i + 1, $"{what} {id} is not part of the requirements the checker read from the gherkin block"));
                }
            }
        }

        return facts;
    }
}

internal sealed record TaskFacts(
    string Id,
    int Line,
    string Repo,
    string? Kind,
    List<string> DependsOn,
    List<string> Uses,
    List<string> Creates,
    List<string> Updates,
    List<string> Deletes,
    List<string> Covers,
    List<string> Supports,
    List<string>? Test,
    List<string>? Compile,
    Dictionary<string, int> FieldLines);

internal sealed record DecisionFacts(string Question, string Owner, int Line);

internal sealed record PlanFacts(string File, List<TaskFacts> Tasks, List<DecisionFacts> Decisions);

internal static partial class PlanCheck
{
    private static readonly string[] Kinds = ["red-green", "test-only", "no-test", "docs"];
    private static readonly string[] Allowed =
        ["id", "repo", "depends_on", "uses", "kind", "creates", "updates", "deletes", "covers", "supports", "test", "compile", "timeout"];

    [GeneratedRegex(@"^### (T[0-9]+):\s*(.*?)\s*$")]
    private static partial Regex TaskHeading();

    [GeneratedRegex(@"^#{1,6}\s+T[0-9]+\b")]
    private static partial Regex TaskShapedHeading();

    [GeneratedRegex(@"^#{1,3} ")]
    private static partial Regex UpToH3();

    [GeneratedRegex(@"^#{1,2} ")]
    private static partial Regex TopHeading();

    [GeneratedRegex(@"^#### ")]
    private static partial Regex H4();

    [GeneratedRegex(@"^#### Tests\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex TestsHeading();

    [GeneratedRegex(@"^## Shared decisions\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex SharedHeading();

    [GeneratedRegex(@"""id""\s*:\s*""T[0-9]+")]
    private static partial Regex RawTaskKey();

    [GeneratedRegex(@"^T[0-9]+$")]
    private static partial Regex TaskId();

    [GeneratedRegex(@"^R[0-9]+(\.[0-9]+)?$")]
    private static partial Regex SpecId();

    [GeneratedRegex(@"^\s*""([^""]+)""\s*:")]
    private static partial Regex FieldLine();

    public static PlanFacts Run(string text, string file, List<Problem> problems)
    {
        var doc = new Doc(text);
        var facts = new PlanFacts(file, [], []);
        doc.ReportUnclosed(file, problems);
        doc.FrontMatter(file, problems, layout2: true);
        if (doc.HeadingLine("## Tasks") < 0)
        {
            problems.Add(new Problem(file, 1, "section `## Tasks` is missing"));
        }

        var claimed = new HashSet<int>();
        var heads = Enumerable.Range(0, doc.Lines.Length).Where(i => doc.IsHeading(i) && TaskHeading().IsMatch(doc.Lines[i])).ToList();
        foreach (var i in Enumerable.Range(0, doc.Lines.Length).Where(i => doc.IsHeading(i) && TaskShapedHeading().IsMatch(doc.Lines[i]) && !heads.Contains(i)))
        {
            problems.Add(new Problem(file, i + 1, $"`{doc.Lines[i].Trim()}` looks like a task heading but is not `### T<n>: <name>`"));
        }

        if (heads.Count == 0)
        {
            problems.Add(new Problem(file, 1, "the plan has no task (`### T<n>: <name>`)"));
        }

        for (var n = 0; n < heads.Count; n++)
        {
            var head = heads[n];
            var id = TaskHeading().Match(doc.Lines[head]).Groups[1].Value;
            var limit = n + 1 < heads.Count ? heads[n + 1] : doc.Lines.Length;
            var end = doc.NextHeading(head + 1, limit, UpToH3());
            var block = doc.FieldsBlock(head + 1, doc.NextHeading(head + 1, end, H4()));
            if (block is null)
            {
                problems.Add(new Problem(file, head + 1, $"task {id} has no ```jsonc fields block before its first #### section"));
            }
            else
            {
                claimed.Add(block.Open);
                if (ReadTask(doc, block, id, head + 1, file, problems) is { } task)
                {
                    facts.Tasks.Add(task);
                }
            }

            if (doc.Find(i => doc.IsHeading(i) && TestsHeading().IsMatch(doc.Lines[i]), head + 1, end) < 0)
            {
                problems.Add(new Problem(file, head + 1, $"task {id} has no `#### Tests` section"));
            }
        }

        ReadDecisions(doc, file, problems, claimed, facts);

        for (var i = 0; i < doc.Lines.Length; i++)
        {
            if (RawTaskKey().IsMatch(doc.Lines[i]) && !claimed.Any(open => InBlock(doc, open, i)))
            {
                problems.Add(new Problem(file, i + 1, $"`{doc.Lines[i].Trim()}` is not part of any task the checker read; quote examples as \"id\": \"<task id>\""));
            }
        }

        return facts;
    }

    private static bool InBlock(Doc doc, int open, int line)
    {
        var f = doc.Fences.First(f => f.Open == open);
        return line > open && (f.Close < 0 || line < f.Close);
    }

    private static TaskFacts? ReadTask(Doc doc, Fence block, string headingId, int headLine, string file, List<Problem> problems)
    {
        var at = block.Open + 1;
        var who = $"task {headingId}";
        if (!Json.TryParse(doc.Text(block), out var f, out var error))
        {
            problems.Add(new Problem(file, at, $"{who} fields are not valid JSONC: {error}"));
            return null;
        }

        if (f.ValueKind != JsonValueKind.Object)
        {
            problems.Add(new Problem(file, at, $"{who} fields are not a set of fields"));
            return null;
        }

        var lines = new Dictionary<string, int>(StringComparer.Ordinal);
        var blockLines = doc.Text(block).Split('\n');
        for (var i = 0; i < blockLines.Length; i++)
        {
            if (FieldLine().Match(blockLines[i]) is { Success: true } m)
            {
                lines.TryAdd(m.Groups[1].Value, at + 1 + i);
            }
        }

        int Line(string key) => lines.TryGetValue(key, out var l) ? l : at;

        foreach (var p in f.EnumerateObject().Where(p => !Allowed.Contains(p.Name)))
        {
            problems.Add(new Problem(file, Line(p.Name), p.Name == "files"
                ? $"{who} has a `files` field: say which paths it creates, updates and deletes instead"
                : $"{who} has an unknown field {p.Name}"));
        }

        foreach (var key in new[] { "id", "repo", "kind" }.Where(k => !f.TryGetProperty(k, out _)))
        {
            problems.Add(new Problem(file, at, key == "kind"
                ? $"{who} lacks kind (one of {string.Join(", ", Kinds)})"
                : $"{who} lacks {key}"));
        }

        var id = Json.String(f, "id");
        if (f.TryGetProperty("id", out _) && (id is null || !TaskId().IsMatch(id)))
        {
            problems.Add(new Problem(file, Line("id"), $"{who} id must be a string like T1"));
        }
        else if (id is not null && id != headingId)
        {
            problems.Add(new Problem(file, Line("id"), $"heading says {headingId}, fields say {id}"));
        }

        var repo = Json.String(f, "repo");
        if (f.TryGetProperty("repo", out _) && string.IsNullOrWhiteSpace(repo))
        {
            problems.Add(new Problem(file, Line("repo"), $"{who} repo must be a non-empty string"));
        }

        var kind = Json.String(f, "kind");
        if (f.TryGetProperty("kind", out _) && (kind is null || !Kinds.Contains(kind)))
        {
            problems.Add(new Problem(file, Line("kind"), $"{who} kind is {f.GetProperty("kind").GetRawText()}, not one of {string.Join(", ", Kinds)}"));
            kind = null;
        }

        List<string> List(string key, Regex? pattern)
        {
            if (!f.TryGetProperty(key, out var v))
            {
                return [];
            }

            if (v.ValueKind != JsonValueKind.Array || v.EnumerateArray().Any(e => e.ValueKind != JsonValueKind.String || e.GetString()!.Length == 0))
            {
                problems.Add(new Problem(file, Line(key), $"{who} {key} must be a list of non-empty strings"));
                return Json.Strings(f, key);
            }

            var items = Json.Strings(f, key);
            foreach (var bad in items.Where(s => pattern is not null && !pattern.IsMatch(s)))
            {
                problems.Add(new Problem(file, Line(key), $"{who} {key} holds {bad}, which is not {(pattern == TaskId() ? "a task ID like T1" : "a spec ID like R1 or R1.2")}"));
            }

            return items;
        }

        List<string>? Argv(string key)
        {
            if (!f.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null)
            {
                return null;
            }

            if (v.ValueKind != JsonValueKind.Array || v.GetArrayLength() == 0 ||
                v.EnumerateArray().Any(e => e.ValueKind != JsonValueKind.String || e.GetString()!.Length == 0))
            {
                problems.Add(new Problem(file, Line(key), $"{who} {key} must be a non-empty argv list of non-empty strings, run with no shell"));
                return null;
            }

            return Json.Strings(f, key);
        }

        if (f.TryGetProperty("timeout", out var timeout) && (timeout.ValueKind != JsonValueKind.Number || !timeout.TryGetInt32(out var t) || t < 1))
        {
            problems.Add(new Problem(file, Line("timeout"), $"{who} timeout must be a whole number of 1 or more"));
        }

        var task = new TaskFacts(
            headingId,
            headLine,
            repo ?? "",
            kind,
            List("depends_on", TaskId()),
            List("uses", null),
            List("creates", null),
            List("updates", null),
            List("deletes", null),
            List("covers", SpecId()),
            List("supports", SpecId()),
            Argv("test"),
            Argv("compile"),
            lines);

        var hasTest = kind is "red-green" or "test-only";
        if (kind is not null && hasTest && task.Test is null)
        {
            problems.Add(new Problem(file, Line("kind"), $"{who} is {kind} but has no test command"));
        }
        else if (kind is not null && !hasTest && task.Test is not null)
        {
            problems.Add(new Problem(file, Line("test"), $"{who} is {kind}, so it has no test command"));
        }

        if (kind is not null && !hasTest && task.Compile is not null)
        {
            problems.Add(new Problem(file, Line("compile"), $"{who} is {kind}, so it has no compile command"));
        }

        var paths = task.Creates.Concat(task.Updates).Concat(task.Deletes).ToList();
        if (paths.Count == 0)
        {
            problems.Add(new Problem(file, at, $"{who} names no path: list what it creates, updates or deletes"));
        }

        foreach (var p in paths.Where(p => !IsRelativeFilePath(p)).Distinct())
        {
            problems.Add(new Problem(file, at, $"{who} path `{p}` is not a relative file path from the repository root"));
        }

        foreach (var p in paths.GroupBy(p => p).Where(g => g.Count() > 1).Select(g => g.Key))
        {
            problems.Add(new Problem(file, at, $"{who} lists `{p}` more than once"));
        }

        return task;
    }

    public static bool IsRelativeFilePath(string path) =>
        path.Length > 0
        && !path.Contains('\\')
        && !path.StartsWith('/')
        && !path.EndsWith('/')
        && !(path.Length > 1 && path[1] == ':')
        && path.Split('/').All(s => s.Length > 0 && s != "." && s != "..");

    private static void ReadDecisions(Doc doc, string file, List<Problem> problems, HashSet<int> claimed, PlanFacts facts)
    {
        var heading = doc.NextHeading(0, doc.Lines.Length, SharedHeading());
        if (heading >= doc.Lines.Length)
        {
            return;
        }

        var end = doc.NextHeading(heading + 1, doc.Lines.Length, TopHeading());
        var block = doc.FieldsBlock(heading + 1, end);
        if (block is null)
        {
            if (!doc.Lines[(heading + 1)..end].All(string.IsNullOrWhiteSpace))
            {
                problems.Add(new Problem(file, heading + 1, "shared decisions are not a ```jsonc list"));
            }

            return;
        }

        claimed.Add(block.Open);
        if (!Json.TryParse(doc.Text(block), out var value, out var error))
        {
            problems.Add(new Problem(file, block.Open + 1, $"shared decisions are not valid JSONC: {error}"));
            return;
        }

        if (value.ValueKind != JsonValueKind.Array)
        {
            problems.Add(new Problem(file, block.Open + 1, "shared decisions are not a list"));
            return;
        }

        var n = 0;
        foreach (var entry in value.EnumerateArray())
        {
            var who = $"shared decision {++n}";
            var question = entry.ValueKind == JsonValueKind.Object ? Json.String(entry, "question") : null;
            var owner = entry.ValueKind == JsonValueKind.Object ? Json.String(entry, "owner") : null;
            var function = entry.ValueKind == JsonValueKind.Object ? Json.String(entry, "function") : null;
            var extra = entry.ValueKind == JsonValueKind.Object
                ? entry.EnumerateObject().Select(p => p.Name).Where(k => k is not ("question" or "owner" or "function")).ToList()
                : [];
            if (string.IsNullOrWhiteSpace(question) || owner is null || !TaskId().IsMatch(owner) || string.IsNullOrWhiteSpace(function) || extra.Count > 0)
            {
                problems.Add(new Problem(file, block.Open + 1, $"{who} must be {{ \"question\", \"owner\": \"T<n>\", \"function\" }} and nothing else"));
                continue;
            }

            facts.Decisions.Add(new DecisionFacts(question, owner, block.Open + 1));
        }
    }
}

/// <summary>The plan against itself and against the spec: dependencies, shared decisions, and scenario coverage.</summary>
internal static class CrossCheck
{
    public static void Run(PlanFacts plan, SpecFacts? spec, List<Problem> problems)
    {
        var file = plan.File;
        int Line(TaskFacts t, string key) => t.FieldLines.TryGetValue(key, out var l) ? l : t.Line;

        var position = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < plan.Tasks.Count; i++)
        {
            if (!position.TryAdd(plan.Tasks[i].Id, i))
            {
                problems.Add(new Problem(file, plan.Tasks[i].Line, $"task ID {plan.Tasks[i].Id} is used twice"));
            }
        }

        foreach (var d in plan.Decisions.Where(d => !position.ContainsKey(d.Owner)))
        {
            problems.Add(new Problem(file, d.Line, $"shared decision \"{d.Question}\" is owned by {d.Owner}, which is not in the plan"));
        }

        var owners = plan.Decisions.GroupBy(d => d.Question).ToDictionary(g => g.Key, g => g.First().Owner, StringComparer.Ordinal);
        var ids = spec?.Ids();
        var coveredBy = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        for (var i = 0; i < plan.Tasks.Count; i++)
        {
            var t = plan.Tasks[i];
            foreach (var dep in t.DependsOn)
            {
                if (!position.TryGetValue(dep, out var at))
                {
                    problems.Add(new Problem(file, Line(t, "depends_on"), $"{t.Id} depends on {dep}, which is not in the plan"));
                }
                else if (at >= i)
                {
                    problems.Add(new Problem(file, Line(t, "depends_on"), $"{t.Id} depends on {dep}, which does not come before it"));
                }
            }

            foreach (var question in t.Uses)
            {
                if (!owners.TryGetValue(question, out var owner))
                {
                    problems.Add(new Problem(file, Line(t, "uses"), $"{t.Id} uses \"{question}\", which no shared decision owns"));
                }
                else if (owner != t.Id && !t.DependsOn.Contains(owner))
                {
                    problems.Add(new Problem(file, Line(t, "uses"), $"{t.Id} uses \"{question}\" but does not depend on its owner {owner}"));
                }
            }

            foreach (var (key, list) in new[] { ("covers", t.Covers), ("supports", t.Supports) })
            {
                foreach (var id in list.Where(id => ids is not null && !ids.Contains(id)))
                {
                    problems.Add(new Problem(file, Line(t, key), $"{t.Id} {key} {id}, which is not in the spec"));
                }
            }

            foreach (var id in t.Covers)
            {
                if (!coveredBy.TryGetValue(id, out var by))
                {
                    coveredBy[id] = by = [];
                }

                by.Add(t.Id);
            }
        }

        if (spec is null)
        {
            return;
        }

        foreach (var r in spec.Requirements.Where(r => r.Id.Length > 0))
        {
            foreach (var s in r.Scenarios.Where(s => s.Id.Length > 0))
            {
                var by = (coveredBy.GetValueOrDefault(s.Id) ?? []).Concat(coveredBy.GetValueOrDefault(r.Id) ?? []).Distinct().ToList();
                if (by.Count == 0)
                {
                    problems.Add(new Problem(spec.File, s.Line, $"scenario {s.Id} is covered by no task"));
                }
                else if (by.Count > 1)
                {
                    problems.Add(new Problem(spec.File, s.Line, $"scenario {s.Id} is covered by {string.Join(" and ", by)}; exactly one task covers it, the others support it"));
                }
            }
        }
    }
}

/// <summary>The plan's paths and test commands against a checkout's working tree (the build's starting point).</summary>
internal static class RepoCheck
{
    public static void Run(PlanFacts plan, string? defaultRoot, Dictionary<string, string> roots, List<Problem> problems)
    {
        foreach (var t in plan.Tasks)
        {
            var root = roots.GetValueOrDefault(t.Repo) ?? defaultRoot;
            if (root is null)
            {
                problems.Add(new Problem(plan.File, t.Line, $"task {t.Id} names repository {t.Repo}, which no --root gives a checkout for"));
                continue;
            }

            bool Exists(string p) => File.Exists(Path.Combine(root, p)) || Directory.Exists(Path.Combine(root, p));

            foreach (var p in t.Creates.Where(p => PlanCheck.IsRelativeFilePath(p) && Exists(p)))
            {
                problems.Add(new Problem(plan.File, t.Line, $"task {t.Id} creates `{p}`, which already exists: list it in updates"));
            }

            foreach (var (key, list) in new[] { ("updates", t.Updates), ("deletes", t.Deletes) })
            {
                foreach (var p in list.Where(p => PlanCheck.IsRelativeFilePath(p) && !Exists(p)))
                {
                    problems.Add(new Problem(plan.File, t.Line, $"task {t.Id} {key} `{p}`, which does not exist{(key == "updates" ? ": list it in creates" : "")}"));
                }
            }

            foreach (var (key, argv) in new[] { ("test", t.Test), ("compile", t.Compile) })
            {
                foreach (var arg in (argv ?? []).Skip(1).Where(NamesPath))
                {
                    var path = arg.TrimEnd('/');
                    var created = t.Creates.Any(c => c == path || c.StartsWith(path + "/", StringComparison.Ordinal));
                    if (t.Deletes.Contains(path))
                    {
                        problems.Add(new Problem(plan.File, t.Line, $"task {t.Id} {key} command names `{arg}`, which the task deletes"));
                    }
                    else if (!created && !Exists(path) && !GitIgnores(root, path))
                    {
                        problems.Add(new Problem(plan.File, t.Line, $"task {t.Id} {key} command names `{arg}`, which neither exists nor is created by the task"));
                    }
                }
            }
        }
    }

    private static bool NamesPath(string arg) =>
        !arg.StartsWith('-') && arg.Contains('/') && arg.IndexOfAny(['=', '~', '*', '?']) < 0 && !arg.Contains("://", StringComparison.Ordinal);

    private static bool GitIgnores(string root, string path)
    {
        try
        {
            using var git = Process.Start(new ProcessStartInfo("git", ["-C", root, "check-ignore", "-q", path])
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            });
            git!.WaitForExit();
            return git.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}

/// <summary>
/// The link between the spec and the tests: each scenario is named by at least one test as <c>&lt;change&gt;/&lt;ID&gt;</c>,
/// and every such name in a test points at a scenario the spec has. The change name keeps IDs of different changes apart.
/// </summary>
internal static class TraceCheck
{
    private static readonly string[] SkipFolders = ["bin", "obj", "node_modules", ".git", "dist", "artifacts", ".angular", "coverage"];
    private static readonly string[] TestFolders = ["test", "tests", "__tests__", "spec", "specs"];
    private static readonly string[] SourceExtensions =
        [".cs", ".fs", ".vb", ".ts", ".tsx", ".js", ".jsx", ".mjs", ".py", ".java", ".kt", ".go", ".rs", ".rb", ".feature"];

    public static void Run(SpecFacts spec, string change, List<string> roots, List<Problem> problems)
    {
        var tag = new Regex($@"(?<![\w/-]){Regex.Escape(change)}/(R[0-9]+(?:\.[0-9]+)?)(?![\w.])");
        var scenarios = spec.Requirements.SelectMany(r => r.Scenarios).Where(s => s.Id.Length > 0).ToList();
        var known = scenarios.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        var rules = spec.Requirements.Select(r => r.Id).Where(id => id.Length > 0).ToHashSet(StringComparer.Ordinal);
        var named = new HashSet<string>(StringComparer.Ordinal);

        foreach (var file in roots.SelectMany(TestFiles).Distinct().Order(StringComparer.Ordinal))
        {
            var lines = File.ReadAllLines(file);
            var show = Path.GetRelativePath(Directory.GetCurrentDirectory(), file).Replace('\\', '/');
            for (var i = 0; i < lines.Length; i++)
            {
                foreach (Match m in tag.Matches(lines[i]))
                {
                    var id = m.Groups[1].Value;
                    if (known.Contains(id))
                    {
                        named.Add(id);
                    }
                    else if (rules.Contains(id))
                    {
                        problems.Add(new Problem(show, i + 1, $"{change}/{id} names a requirement; name the scenario the test proves, such as {change}/{id}.1"));
                    }
                    else
                    {
                        problems.Add(new Problem(show, i + 1, $"{change}/{id} is not a scenario of the spec: the test drifted from it, or the spec lost a scenario"));
                    }
                }
            }
        }

        foreach (var s in scenarios.Where(s => !named.Contains(s.Id)))
        {
            problems.Add(new Problem(spec.File, s.Line, $"scenario {s.Id} is named by no test (tag one as {change}/{s.Id})"));
        }
    }

    private static IEnumerable<string> TestFiles(string root)
    {
        if (File.Exists(root))
        {
            return [root];
        }

        if (!Directory.Exists(root))
        {
            return [];
        }

        var files = new List<string>();
        var pending = new Stack<(string Dir, bool InTests)>();
        pending.Push((root, IsTestFolder(Path.GetFileName(root))));
        while (pending.Count > 0)
        {
            var (dir, inTests) = pending.Pop();
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                var name = Path.GetFileName(sub);
                if (!SkipFolders.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    pending.Push((sub, inTests || IsTestFolder(name)));
                }
            }

            files.AddRange(Directory.EnumerateFiles(dir).Where(f =>
                SourceExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase) && (inTests || IsTestFile(Path.GetFileName(f)))));
        }

        return files;
    }

    private static bool IsTestFolder(string name) =>
        TestFolders.Contains(name, StringComparer.OrdinalIgnoreCase)
        || name.EndsWith(".Tests", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".Test", StringComparison.OrdinalIgnoreCase);

    private static bool IsTestFile(string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        return stem.EndsWith("Tests", StringComparison.Ordinal) || stem.EndsWith("Test", StringComparison.Ordinal)
            || stem.EndsWith(".spec", StringComparison.OrdinalIgnoreCase) || stem.EndsWith(".test", StringComparison.OrdinalIgnoreCase)
            || stem.EndsWith("_test", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("test_", StringComparison.OrdinalIgnoreCase)
            || Path.GetExtension(name).Equals(".feature", StringComparison.OrdinalIgnoreCase);
    }
}
