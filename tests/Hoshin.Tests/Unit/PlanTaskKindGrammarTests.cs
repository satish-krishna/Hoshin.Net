using Hoshin.Workflow.Documents;
using Xunit;

namespace Hoshin.Tests.Unit;

/// <summary>
/// D14: the plan grammar declares how every task is verified (<c>kind</c>) and which paths it creates, updates and
/// deletes. Nothing about a task is inferred: a plan that leaves one of these out, or contradicts itself, is refused.
/// </summary>
public sealed class PlanTaskKindGrammarTests
{
    private static PlanReadResult Read(string fields) => TestServices.PlanReader.Read(
        $$"""
        ```jsonc
        { "layout": 2, "system": "demo" }
        ```

        # Plan: Kinds

        ## Tasks

        ### T1: The task

        ```jsonc
        {{fields}}
        ```

        #### Change

        Change it.

        #### Tests

        Test it.
        """,
        "plan.md");

    private static List<string> Problems(string fields) => Read(fields).Problems.Select(p => p.Message).ToList();

    [Theory]
    [InlineData("red-green", PlanTaskKind.RedGreen, """ "test": ["node", "--test", "test/a.test.mjs"], "creates": ["test/a.test.mjs"], "updates": ["src/a.mjs"] """)]
    [InlineData("test-only", PlanTaskKind.TestOnly, """ "test": ["node", "--test", "test/a.test.mjs"], "updates": ["test/a.test.mjs"] """)]
    [InlineData("no-test", PlanTaskKind.NoTest, """ "updates": ["config/app.json"] """)]
    [InlineData("docs", PlanTaskKind.Docs, """ "updates": ["README.md"], "creates": ["docs/guide.md"], "deletes": ["docs/old.md"] """)]
    public void EachKind_ReadsWithItsPaths(string wire, PlanTaskKind kind, string rest)
    {
        var read = Read($$"""{ "id": "T1", "repo": "app", "kind": "{{wire}}", {{rest}} }""");

        Assert.Empty(read.Problems);
        var task = Assert.Single(read.Document!.Tasks);
        Assert.Equal(kind, task.Kind);
        Assert.NotEmpty(task.Creates.Concat(task.Updates).Concat(task.Deletes));
    }

    [Fact]
    public void ATaskWithNoKind_IsRefused_NamingTheKinds()
    {
        var problems = Problems("""{ "id": "T1", "repo": "app", "updates": ["src/a.mjs"] }""");

        Assert.Contains(problems, p => p.Contains("lack kind", StringComparison.Ordinal) && p.Contains("red-green, test-only, no-test, docs", StringComparison.Ordinal));
    }

    [Fact]
    public void AnUnknownKind_IsRefused()
    {
        var problems = Problems("""{ "id": "T1", "repo": "app", "kind": "refactor", "updates": ["src/a.mjs"] }""");

        Assert.Contains(problems, p => p.Contains("kind", StringComparison.Ordinal) && p.Contains("red-green, test-only, no-test, docs", StringComparison.Ordinal));
    }

    [Fact]
    public void Files_IsRefused_SayingWhatToWriteInstead()
    {
        var problems = Problems("""{ "id": "T1", "repo": "app", "kind": "no-test", "files": ["config/app.json"] }""");

        Assert.Contains(problems, p => p.Contains("unknown field files", StringComparison.Ordinal) && p.Contains("creates, updates and deletes", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("red-green")]
    [InlineData("test-only")]
    public void AKindWithATest_IsRefused_WithoutOne(string wire)
    {
        var problems = Problems($$"""{ "id": "T1", "repo": "app", "kind": "{{wire}}", "updates": ["test/a.test.mjs"] }""");

        Assert.Contains($"task T1 is {wire} but has no test command", problems);
    }

    [Theory]
    [InlineData("no-test")]
    [InlineData("docs")]
    public void AKindWithoutATest_IsRefused_WithOne(string wire)
    {
        var problems = Problems($$"""{ "id": "T1", "repo": "app", "kind": "{{wire}}", "updates": ["README.md"], "test": ["node", "--test"] }""");

        Assert.Contains($"task T1 is {wire}, so it has no test command", problems);
    }

    [Fact]
    public void ATaskWithNoPath_IsRefused()
    {
        var problems = Problems("""{ "id": "T1", "repo": "app", "kind": "no-test" }""");

        Assert.Contains("task T1 names no path: list what it creates, updates or deletes", problems);
    }

    [Theory]
    [InlineData("/src/a.mjs")]
    [InlineData("src\\\\a.mjs")]
    [InlineData("../app/src/a.mjs")]
    [InlineData("src/./a.mjs")]
    [InlineData("src/")]
    [InlineData("C:/src/a.mjs")]
    public void APathThatIsNotRelativeToTheRoot_IsRefused(string path)
    {
        var problems = Problems($$"""{ "id": "T1", "repo": "app", "kind": "no-test", "updates": ["{{path}}"] }""");

        Assert.Contains(problems, p => p.Contains("is not a relative file path from the repository root", StringComparison.Ordinal));
    }

    [Fact]
    public void APathListedTwice_IsRefused()
    {
        var problems = Problems("""{ "id": "T1", "repo": "app", "kind": "no-test", "updates": ["a.json"], "deletes": ["a.json"] }""");

        Assert.Contains("task T1 lists `a.json` more than once", problems);
    }
}
