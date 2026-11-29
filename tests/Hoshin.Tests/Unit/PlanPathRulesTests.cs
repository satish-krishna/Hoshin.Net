using Hoshin.Workflow.Documents;
using Hoshin.Workflow.Engine;
using Xunit;

namespace Hoshin.Tests.Unit;

/// <summary>
/// D14: the plan check verifies each task's paths against the base branch of its repository and the class of each path
/// (test, doc or other) against the task's kind. Paths are from the repository's root.
/// </summary>
public sealed class PlanPathRulesTests
{
    private static readonly string[] OnBase = ["src/a.mjs", "test/a.test.mjs", "README.md", "docs/guide.md", "engine/tests/E.Tests/E.Tests.csproj", "engine/tests/E.Tests"];
    private static readonly string[] Tests = WorkflowPlan.DefaultTestPatterns;
    private static readonly string[] Docs = PlanPathRules.DefaultDocPatterns;

    private static ParsedTask Task(
        PlanTaskKind kind,
        string[]? creates = null,
        string[]? updates = null,
        string[]? deletes = null,
        string[]? test = null,
        string[]? compile = null) =>
        new("T1", "The task", "app", [], [], kind, [.. creates ?? []], [.. updates ?? []], [.. deletes ?? []], [], [], test, compile, [], "", 7);

    private static List<string> Base(ParsedTask task) => PlanPathRules.BaseProblems(task, "main", p => OnBase.Contains(p), p => p.StartsWith("node_modules/", StringComparison.Ordinal) || p.StartsWith("dist/", StringComparison.Ordinal));

    private static List<string> Kind(ParsedTask task, string[]? docs = null) => PlanPathRules.KindProblems(task, Tests, docs ?? Docs);

    [Fact]
    public void APlanWhosePathsHoldOnTheBase_HasNoProblem()
    {
        var task = Task(PlanTaskKind.RedGreen, creates: ["test/b.test.mjs"], updates: ["src/a.mjs"], deletes: ["docs/guide.md"], test: ["node", "--test", "test/b.test.mjs"]);

        Assert.Empty(Base(task));
        Assert.Empty(Kind(task));
    }

    [Fact]
    public void Creates_MustNotBeOnTheBase()
    {
        Assert.Contains("task T1 creates `src/a.mjs`, which is already on the base branch main: list it in updates", Base(Task(PlanTaskKind.NoTest, creates: ["src/a.mjs"])));
    }

    [Fact]
    public void UpdatesAndDeletes_MustBeOnTheBase()
    {
        var problems = Base(Task(PlanTaskKind.NoTest, updates: ["Durable/a.cs"], deletes: ["src/gone.mjs"]));

        Assert.Contains(problems, p => p.StartsWith("task T1 updates `Durable/a.cs`, which is not on the base branch main", StringComparison.Ordinal));
        Assert.Contains("task T1 deletes `src/gone.mjs`, which is not on the base branch main", problems);
    }

    /// <summary>REAL-RUN-1 F8: the test command named the project from the app's folder; commands run at the root.</summary>
    [Fact]
    public void ATestCommandPath_MustBeOnTheBaseOrCreatedByTheTask()
    {
        var f8 = Task(PlanTaskKind.TestOnly, updates: ["engine/tests/E.Tests/ClockTests.cs"], test: ["dotnet", "test", "tests/E.Tests", "--filter", "FullyQualifiedName~ClockTests"]);
        var root = f8 with { Test = ["dotnet", "test", "engine/tests/E.Tests", "--filter", "FullyQualifiedName~ClockTests"] };
        var created = Task(PlanTaskKind.RedGreen, creates: ["engine/tests/New/New.csproj", "engine/tests/New/NewTests.cs"], updates: ["src/a.mjs"], test: ["dotnet", "test", "./engine/tests/New/"]);

        Assert.Contains(Base(f8), p => p.StartsWith("task T1 test command names `tests/E.Tests`, which is not on the base branch main and is not a path the task creates", StringComparison.Ordinal));
        Assert.DoesNotContain(Base(root), p => p.Contains("test command", StringComparison.Ordinal));
        Assert.Empty(Base(created));
    }

    /// <summary>An installed tool or build output is gitignored and never on the base; it is not a plan path.</summary>
    [Fact]
    public void ACommandPathGitIgnores_IsNotChecked()
    {
        Assert.Empty(Base(Task(PlanTaskKind.RedGreen, creates: ["test/b.test.mjs"], updates: ["src/a.mjs"], test: ["node", "node_modules/testkit/run.mjs", "dist/b.test.js"])));
    }

    [Fact]
    public void AnIgnoredPath_InUpdates_IsStillChecked()
    {
        Assert.Contains(Base(Task(PlanTaskKind.NoTest, updates: ["dist/app.js"])), p => p.StartsWith("task T1 updates `dist/app.js`", StringComparison.Ordinal));
    }

    [Fact]
    public void ACommandPath_MustNotBeOneTheTaskDeletes()
    {
        var problems = Base(Task(PlanTaskKind.NoTest, deletes: ["src/a.mjs"], compile: ["node", "--check", "src/a.mjs"]));

        Assert.Contains("task T1 compile command names `src/a.mjs`, which the task deletes", problems);
    }

    [Theory]
    [InlineData("--filter")]
    [InlineData("Category=Unit")]
    [InlineData("FullyQualifiedName~A/B")]
    [InlineData("test/**/*.mjs")]
    [InlineData("https://example.com/a")]
    [InlineData("NoSlash.Tests")]
    public void AnArgumentThatIsNotAPath_IsNotChecked(string arg)
    {
        Assert.Empty(PlanPathRules.PathArguments(["dotnet", arg]));
    }

    [Theory]
    [InlineData("src/a.mjs", PlanPathClass.Other)]
    [InlineData("test/a.test.mjs", PlanPathClass.Test)]
    [InlineData("tests/fixtures/notes.md", PlanPathClass.Test)]
    [InlineData("README.md", PlanPathClass.Doc)]
    [InlineData("engine/README.md", PlanPathClass.Doc)]
    [InlineData("docs/diagram.png", PlanPathClass.Doc)]
    [InlineData("engine/docs/diagram.png", PlanPathClass.Doc)]
    [InlineData(".github/workflows/ci.yml", PlanPathClass.Other)]
    public void APath_IsATestThenADocThenOther(string path, PlanPathClass expected)
    {
        Assert.Equal(expected, PlanPathRules.Classify(path, Tests, Docs));
    }

    [Fact]
    public void DocPatterns_ReplaceTheDefaults()
    {
        Assert.Equal(PlanPathClass.Other, PlanPathRules.Classify("README.md", Tests, ["handbook/**"]));
        Assert.Equal(PlanPathClass.Doc, PlanPathRules.Classify("handbook/a.txt", Tests, ["handbook/**"]));
    }

    [Theory]
    [InlineData(new[] { "src/a.mjs" }, "task T1 is red-green but lists no test path")]
    [InlineData(new[] { "test/a.test.mjs", "README.md" }, "task T1 is red-green but lists only tests and docs")]
    public void RedGreen_ChangesATestAndSomethingElse(string[] updates, string problem)
    {
        Assert.Contains(Kind(Task(PlanTaskKind.RedGreen, updates: updates, test: ["node", "--test"])), p => p.StartsWith(problem, StringComparison.Ordinal));
    }

    [Fact]
    public void RedGreen_MayAlsoChangeDocs()
    {
        Assert.Empty(Kind(Task(PlanTaskKind.RedGreen, updates: ["test/a.test.mjs", "src/a.mjs", "README.md"], test: ["node", "--test"])));
    }

    [Fact]
    public void TestOnly_ChangesTestsAndDocsOnly()
    {
        Assert.Empty(Kind(Task(PlanTaskKind.TestOnly, updates: ["test/a.test.mjs", "README.md"], test: ["node", "--test"])));
        Assert.Contains(Kind(Task(PlanTaskKind.TestOnly, updates: ["test/a.test.mjs", ".github/workflows/ci.yml"], test: ["node", "--test"])),
            p => p.StartsWith("task T1 is test-only, but `.github/workflows/ci.yml` is not a test or a doc path", StringComparison.Ordinal));
        Assert.Contains(Kind(Task(PlanTaskKind.TestOnly, updates: ["README.md"], test: ["node", "--test"])),
            p => p.StartsWith("task T1 is test-only but lists no test path", StringComparison.Ordinal));
    }

    /// <summary>REAL-RUN-1 F6: a task that changed a test was declared as having none.</summary>
    [Fact]
    public void NoTest_ChangesNoTest_AndSomethingOtherThanDocs()
    {
        Assert.Empty(Kind(Task(PlanTaskKind.NoTest, updates: [".github/workflows/ci.yml", "README.md"])));
        Assert.Contains("task T1 is no-test, but `test/a.test.mjs` is a test path: a task that changes a test is red-green or test-only",
            Kind(Task(PlanTaskKind.NoTest, updates: ["test/a.test.mjs", "src/a.mjs"])));
        Assert.Contains("task T1 is no-test but lists only docs: a task that changes only docs is docs",
            Kind(Task(PlanTaskKind.NoTest, updates: ["README.md"])));
    }

    [Fact]
    public void Docs_ChangesOnlyDocs()
    {
        Assert.Empty(Kind(Task(PlanTaskKind.Docs, updates: ["README.md", "docs/a.png"])));
        var problems = Kind(Task(PlanTaskKind.Docs, updates: ["README.md", "src/a.mjs", "test/a.test.mjs"]));

        Assert.Contains(problems, p => p.StartsWith("task T1 is docs, but `src/a.mjs` is not a doc path", StringComparison.Ordinal));
        Assert.Contains("task T1 is docs, but `test/a.test.mjs` is a test path, not a doc path", problems);
    }
}
