using System.Text.Json.Nodes;
using Hoshin.Tests.Unit;
using Hoshin.Workflow.Git;
using Hoshin.Workflows.Activities;
using Hoshin.Workflows.Git;

namespace Hoshin.Tests.Statecharts;

/// <summary>
/// A master repository holding an accepted two-task plan (T1 has signatures, T2 has none) and a product repository on <c>main</c>.
/// Shared by the tests of the steps that start and judge a task.
/// </summary>
internal sealed class TaskLoopFixture : IDisposable
{
    public const string ChangeDir = "intent/demo/greeting";
    public const string Branch = "fix/greeting";
    public const string ExistingSource = """
        namespace Demo;

        public class Greeter
        {
            public string Existing()
            {
                return "hi";
            }
        }
        """;

    /// <summary>The scaffold of T1: a stub inserted above the existing method, which keeps its logic.</summary>
    public const string StubSource = """
        namespace Demo;

        public class Greeter
        {
            public string Greet(string name)
            {
                throw new System.NotImplementedException();
            }

            public string Existing()
            {
                return "hi";
            }
        }
        """;

    private const string Plan = """
        ```jsonc
        { "layout": 2, "system": "demo" }
        ```

        # Plan: Greeting

        ## Tasks

        ### T1: Greet

        ```jsonc
        { "id": "T1", "kind": "red-green", "repo": "app",
          "creates": ["tests/GreeterTests.cs"], "updates": ["src/Greeter.cs"],
          "test": ["dotnet", "test", "tests/GreeterTests.cs"],
          "signatures": ["public string Greet(string name)"] }
        ```

        #### Change

        Greet by name.

        #### Tests

        Greeting a name returns the greeting.

        ### T2: Farewell

        ```jsonc
        { "id": "T2", "kind": "red-green", "repo": "app",
          "creates": ["tests/FarewellTests.cs"], "updates": ["src/Greeter.cs"],
          "test": ["dotnet", "test", "tests/FarewellTests.cs"] }
        ```

        #### Change

        Say goodbye.

        #### Tests

        Saying goodbye returns the farewell.
        """;

    private static readonly string[] Docs = ["intent", "spec", "plan"];

    private readonly TempDir _tmp = new("hoshin-taskloop-");

    public TaskLoopFixture(Func<string, string>? editPlan = null, Dictionary<string, string>? productFiles = null)
    {
        Client = new ProcessGitClient(new ProcessCommandRunner());
        Git = new ChangeGit(Client, Client, Client, Client);
        Master = TestGitFixture.InitRepo(
            Path.Combine(_tmp.Path, "master"),
            new Dictionary<string, string>
            {
                [$"{ChangeDir}/intent.md"] = "# intent\n",
                [$"{ChangeDir}/spec.md"] = "# spec\n",
                [$"{ChangeDir}/plan.md"] = editPlan is null ? Plan : editPlan(Plan),
            });
        Product = TestGitFixture.InitRepo(
            Path.Combine(_tmp.Path, "app"),
            productFiles ?? new Dictionary<string, string> { ["src/Greeter.cs"] = ExistingSource + "\n" });
    }

    public ProcessGitClient Client { get; }

    public ChangeGit Git { get; }

    public string Master { get; }

    public string Product { get; }

    public void Dispose() => _tmp.Dispose();

    /// <summary>Creates the change branch at <c>main</c> and puts the product checkout on it, as the Workbench does before a run.</summary>
    public string CheckoutChangeBranch()
    {
        TestGitFixture.Git(Product, "checkout", "-q", "-b", Branch);
        return Git.Tip(Product, Branch)!;
    }

    /// <summary>Commits an empty step commit carrying the task's trailers on the change branch.</summary>
    public void CommitStep(string taskId, string step)
    {
        TestGitFixture.Git(Product, "commit", "-q", "--allow-empty", "-m", $"step {taskId} {step}", "-m", $"Hoshin-Task: {taskId}\nHoshin-Step: {step}");
    }

    public ActivityContext Context(string state, int taskIndex = 0, int attempt = 0, string? runHead = null, JsonObject? extra = null)
    {
        var blobs = new JsonObject();
        foreach (var d in Docs)
        {
            blobs[d] = Git.BlobAt(Master, "main", $"{ChangeDir}/{d}.md");
        }

        var data = new JsonObject
        {
            ["system"] = "demo",
            ["masterRepo"] = Master,
            ["masterBranch"] = "main",
            ["changeDir"] = ChangeDir,
            ["repo"] = Product,
            ["branch"] = Branch,
            ["base"] = "main",
            ["taskIndex"] = taskIndex,
            ["attempt"] = attempt,
            ["accepted"] = blobs,
        };
        if (runHead is not null)
        {
            data["run"] = new JsonObject { ["key"] = "greeting-scaffold-0-0-5", ["head"] = runHead };
        }

        foreach (var (k, v) in extra ?? [])
        {
            data[k] = v?.DeepClone();
        }

        return new ActivityContext("greeting", 5, state, data);
    }

    /// <summary>Commits an edit to the accepted plan in the master repository, which is drift.</summary>
    public void EditPlanByHand() => TestGitFixture.Commit(Master, new() { [$"{ChangeDir}/plan.md"] = Plan + "\nEdited by hand.\n" });
}
