using System.Text.Json;
using System.Text.RegularExpressions;

namespace Poc.Steps;

public sealed record PlanTask(string Id, string Title, IReadOnlyList<string> Production, IReadOnlyList<string> Tests, string Test, string Raw);

/// <summary>
/// The prototype's own plan format, parsed here instead of with Hoshin's PlanReader (which needs the full Layout 2 document). Each task is a
/// <c>### T&lt;n&gt;: title</c> heading followed by a fenced json block with <c>production</c>, <c>tests</c> and <c>test</c>.
/// </summary>
public static partial class Plan
{
    public const string Format = """
        Each task is a level-3 heading `### T<n>: <title>` (T1, T2, ... in order), followed by prose, followed by exactly one fenced ```json block:

        ```json
        { "production": ["path/from/repo/root.cs"], "tests": ["path/to/Tests.cs"], "test": "dotnet test path/to/Tests.csproj --filter \"FullyQualifiedName~SomeTests\"" }
        ```

        `production` lists every production file the task creates or changes, `tests` every test file, both from the repository root with forward slashes. `test` is a command run from the repository root that runs only that task's tests.
        """;

    [GeneratedRegex(@"^###\s+(T\d+):\s*(.*)$", RegexOptions.Multiline)]
    private static partial Regex TaskHeading();

    [GeneratedRegex(@"```json\s*\n(.*?)\n\s*```", RegexOptions.Singleline)]
    private static partial Regex JsonBlock();

    public static (IReadOnlyList<PlanTask> Tasks, string? Problem) Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return ([], "the plan is missing or empty");

        var heads = TaskHeading().Matches(text);
        if (heads.Count == 0) return ([], "the plan has no '### T<n>: title' task headings");

        var tasks = new List<PlanTask>();
        for (var i = 0; i < heads.Count; i++)
        {
            var start = heads[i].Index;
            var end = i + 1 < heads.Count ? heads[i + 1].Index : text.Length;
            var body = text[start..end];
            var id = heads[i].Groups[1].Value;
            var block = JsonBlock().Match(body);
            if (!block.Success) return ([], $"{id} has no ```json field block");
            try
            {
                using var doc = JsonDocument.Parse(block.Groups[1].Value);
                var root = doc.RootElement;
                var prod = Strings(root, "production");
                var tests = Strings(root, "tests");
                var test = root.TryGetProperty("test", out var t) ? t.GetString() ?? "" : "";
                if (prod.Count == 0) return ([], $"{id} lists no production files");
                if (tests.Count == 0) return ([], $"{id} lists no test files");
                if (string.IsNullOrWhiteSpace(test)) return ([], $"{id} has no test command");
                tasks.Add(new PlanTask(id, heads[i].Groups[2].Value.Trim(), prod, tests, test, body.Trim()));
            }
            catch (JsonException ex)
            {
                return ([], $"{id}'s field block is not valid JSON: {ex.Message}");
            }
        }
        return (tasks, null);
    }

    private static List<string> Strings(JsonElement root, string name) =>
        root.TryGetProperty(name, out var arr) && arr.ValueKind == JsonValueKind.Array
            ? arr.EnumerateArray().Select(e => Git.Norm(e.GetString() ?? "")).Where(s => s.Length > 0).ToList()
            : [];
}
