using System.Text;
using System.Text.Json.Nodes;
using Hoshin.Host;
using Hoshin.Tests.Unit;
using Hoshin.Workflow.Git;
using Hoshin.Workflows.Steps;
using Microsoft.Extensions.DependencyInjection;
using Shokunin.Hosting;

namespace Hoshin.Tests.Statecharts;

/// <summary>One plan task of a scripted change: the test the write-tests run writes and the production source the implement run leaves behind.</summary>
internal sealed record ScriptedTask(string Id, string Name, string Covers, string TestPath, string TestSource, string Source);

/// <summary>
/// A master repository (on <c>main</c>) and a small real xUnit product repository (a <c>textkit.csproj</c> that compiles <c>src</c> and <c>tests</c>), each with a bare
/// <c>origin</c>, in one temporary folder. Several changes can share them.
/// </summary>
internal sealed class WalkWorld : IDisposable
{
    private const string Project = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
            <ImplicitUsings>enable</ImplicitUsings>
            <Nullable>enable</Nullable>
            <IsPackable>false</IsPackable>
          </PropertyGroup>
          <ItemGroup>
            <PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.8.1" />
            <PackageReference Include="xunit" Version="2.9.3" />
            <PackageReference Include="xunit.runner.visualstudio" Version="3.1.5" />
          </ItemGroup>
        </Project>
        """;

    private const string Initial = """
        namespace Demo;

        public static class Greeter
        {
            public static string Hello() => "hi";

            public static string Bye() => "bye";
        }
        """;

    private readonly TempDir _tmp = new("hoshin-walk-");

    public WalkWorld()
    {
        Master = TestGitFixture.InitRepo(Path.Combine(_tmp.Path, "master"), new Dictionary<string, string> { ["README.md"] = "# master\n" });
        Product = TestGitFixture.InitRepo(
            Path.Combine(_tmp.Path, "app"),
            new Dictionary<string, string> { ["textkit.csproj"] = Project, [".gitignore"] = "bin/\nobj/\n", ["src/Greeter.cs"] = Initial + "\n" });
        Directory.CreateDirectory(OutcomeDir);
    }

    public string Root => _tmp.Path;

    public string Master { get; }

    public string Product { get; }

    /// <summary>Where the Workbench keeps the outcomes it has not delivered yet.</summary>
    public string OutcomeDir => Path.Combine(_tmp.Path, "outcomes");

    public string StoreRoot => Path.Combine(_tmp.Path, "store");

    public void Dispose() => _tmp.Dispose();

    /// <summary>A change of <paramref name="tasks"/> plan tasks (one or two). A test sleeps <paramref name="sleepMs"/> milliseconds, so a judge that runs it takes that long.</summary>
    public WalkChange Change(string name, int tasks = 2, int sleepMs = 0)
    {
        var change = new WalkChange(this, name, tasks, sleepMs);
        TestGitFixture.Git(Master, "branch", change.MasterBranch, "main");
        return change;
    }
}

/// <summary>The scripted content of one change, and the data its entity is created with.</summary>
internal sealed class WalkChange
{
    private const string Intent = TestGitFixture.IntentText + """


        ## Problem

        Nobody is greeted.

        ## Proposed outcome

        Everybody is greeted.

        ## Affected users and systems

        Visitors.

        ## Constraints

        None.

        ## Decisions

        None.

        ## Open questions

        None.
        """;

    private static readonly string[] Documents = ["intent", "spec", "plan"];

    public WalkChange(WalkWorld world, string name, int taskCount, int sleepMs)
    {
        World = world;
        Name = name;
        Tasks = [.. AllTasks(sleepMs).Take(taskCount)];
    }

    public WalkWorld World { get; }

    public string Name { get; }

    public string ChangeDir => $"intent/demo/{Name}";

    public string MasterBranch => $"docs/{Name}";

    public string Branch => $"fix/{Name}";

    public IReadOnlyList<ScriptedTask> Tasks { get; }

    public string Spec()
    {
        var scenarios = new StringBuilder();
        for (var i = 0; i < Tasks.Count; i++)
        {
            scenarios.Append($"\n    @R1.{i + 1}\n    Scenario: Behavior {i + 1}\n      Given a build\n      Then the engineer sees behavior {i + 1}\n");
        }

        return "```jsonc\n{ \"layout\": 2, \"system\": \"demo\" }\n```\n\n# Spec\n\n```gherkin\nFeature: Greeting\n  @R1 @from:outcome-1\n  Rule: The engineer sees a greeting"
            + scenarios + "```\n";
    }

    public string Plan(string? extra = null)
    {
        var text = new StringBuilder("```jsonc\n{ \"layout\": 2, \"system\": \"demo\" }\n```\n\n# Plan: Greeting\n\n## Tasks\n");
        for (var i = 0; i < Tasks.Count; i++)
        {
            var t = Tasks[i];
            var depends = i == 0 ? "[]" : $"[\"{Tasks[i - 1].Id}\"]";
            text.Append($"\n### {t.Id}: {t.Name}\n\n```jsonc\n{{ \"id\": \"{t.Id}\", \"kind\": \"red-green\", \"creates\": [\"{t.TestPath}\"], \"updates\": [\"src/Greeter.cs\"], \"repo\": \"app\",\n  \"test\": [\"dotnet\", \"test\"], \"depends_on\": {depends}, \"covers\": [\"{t.Covers}\"] }}\n```\n\n#### Change\n\n{t.Name}.\n\n#### Tests\n\nTest it first.\n");
        }

        return text + (extra ?? "");
    }

    public string Document(string doc) => doc switch
    {
        "intent" => Intent,
        "spec" => Spec(),
        _ => Plan(),
    };

    /// <summary>The data a change entity is created with, as the Workbench creates it.</summary>
    public JsonObject Data() => new()
    {
        ["system"] = "demo",
        ["masterRepo"] = World.Master,
        ["changeDir"] = ChangeDir,
        ["masterBranch"] = MasterBranch,
        ["repo"] = World.Product,
        ["repoEntity"] = RepoLock.EntityId(World.Product),
        ["branch"] = Branch,
        ["base"] = "main",
        ["request"] = "Make the greeter greet and say goodbye.",
    };

    public string RepoEntity => RepoLock.EntityId(World.Product);

    /// <summary>The blob ids of the three documents on the master branch, as the engineer's acceptance records them.</summary>
    public JsonObject Accepted()
    {
        var blobs = new JsonObject();
        foreach (var doc in Documents)
        {
            blobs[doc] = TestGitFixture.Git(World.Master, "rev-parse", $"{MasterBranch}:{ChangeDir}/{doc}.md");
        }

        return new JsonObject { ["accepted"] = blobs };
    }

    /// <summary>Commits an edit to the accepted plan on the master branch, which is drift. The master checkout must be on that branch.</summary>
    public void EditPlanByHand() =>
        TestGitFixture.Commit(World.Master, new() { [$"{ChangeDir}/plan.md"] = Plan("\nEdited by hand.\n") }, "docs: edit the plan by hand");

    private static IEnumerable<ScriptedTask> AllTasks(int sleepMs)
    {
        var sleep = sleepMs > 0 ? $"Thread.Sleep({sleepMs}); " : "";
        yield return new ScriptedTask(
            "T1",
            "Greet",
            "R1.1",
            "tests/HelloTests.cs",
            $"using Xunit;\npublic class HelloTests {{ [Fact] public void Says_hello() {{ {sleep}Assert.Equal(\"Hello\", Demo.Greeter.Hello()); }} }}\n",
            "namespace Demo;\n\npublic static class Greeter\n{\n    public static string Hello() => \"Hello\";\n\n    public static string Bye() => \"bye\";\n}\n");
        yield return new ScriptedTask(
            "T2",
            "Farewell",
            "R1.2",
            "tests/ByeTests.cs",
            "using Xunit;\npublic class ByeTests { [Fact] public void Says_goodbye() => Assert.Equal(\"Goodbye\", Demo.Greeter.Bye()); }\n",
            "namespace Demo;\n\npublic static class Greeter\n{\n    public static string Hello() => \"Hello\";\n\n    public static string Bye() => \"Goodbye\";\n}\n");
    }
}

/// <summary>A pull request client that opens nothing on a network: it hands out numbered urls and remembers every pull request it opened.</summary>
internal sealed class WalkPullRequests : IPullRequestClient
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, PullRequestRef> _open = [];

    public List<(string Repo, OpenPullRequestInput Input)> Opened { get; } = [];

    public string? HostOf(string remote) => "example.test";

    /// <summary>The sign-in problem every check reports until a test clears it; null means signed in.</summary>
    public volatile string? SignInFailure;

    public string? SignInProblem(string cwd, string? host) => SignInFailure;

    public PullRequestRef? OpenPullRequest(string cwd, string branch)
    {
        lock (_gate)
        {
            return _open.GetValueOrDefault($"{cwd}|{branch}");
        }
    }

    public OpenPullRequestResult OpenNew(string cwd, OpenPullRequestInput pr)
    {
        lock (_gate)
        {
            Opened.Add((cwd, pr));
            var made = new PullRequestRef($"https://example.test/pr/{Opened.Count}", Opened.Count);
            _open[$"{cwd}|{pr.Head}"] = made;
            return new OpenPullRequestResult(made, null);
        }
    }

    public string? StateOf(string cwd, string url) => PullRequestStates.Open;
}

/// <summary>
/// Runs every command for real, until a test arms it: the next command then waits until the test releases it, which holds the activity that issued it
/// in progress for as long as the test needs.
/// </summary>
internal sealed class GateCommandRunner(ICommandRunner inner) : ICommandRunner, IDisposable
{
    private readonly ManualResetEventSlim _released = new(initialState: true);
    private readonly ManualResetEventSlim _blocked = new(initialState: false);
    private int _armed;

    public void Arm()
    {
        _blocked.Reset();
        _released.Reset();
        Volatile.Write(ref _armed, 1);
    }

    /// <summary>Waits until a command is held at the gate.</summary>
    public void WaitBlocked(TimeSpan timeout) =>
        _ = _blocked.Wait(timeout) ? true : throw new TimeoutException("No command reached the armed gate.");

    public void Release() => _released.Set();

    public void Dispose()
    {
        _released.Set();
        _released.Dispose();
        _blocked.Dispose();
    }

    public CommandOutcome Run(CommandRequest request)
    {
        Hold();
        return inner.Run(request);
    }

    public Task<CommandOutcome> RunAsync(CommandRequest request, CancellationToken cancellationToken = default)
    {
        Hold();
        return inner.RunAsync(request, cancellationToken);
    }

    private void Hold()
    {
        if (Interlocked.Exchange(ref _armed, 0) == 1)
        {
            _blocked.Set();
            _ = _released.Wait(TimeSpan.FromSeconds(60));
        }
    }
}

/// <summary>An in-process host whose pull requests and git commands are the walk's own, and the scripted Workbench that serves it.</summary>
internal sealed class WalkEnvironment : IAsyncDisposable
{
    private WalkEnvironment(HostFixture host, WalkPullRequests pullRequests, GateCommandRunner gate)
    {
        Host = host;
        PullRequests = pullRequests;
        Gate = gate;
    }

    public HostFixture Host { get; }

    public WalkPullRequests PullRequests { get; }

    public GateCommandRunner Gate { get; }

    public static async Task<WalkEnvironment> Start()
    {
        var prs = new WalkPullRequests();
        var gate = new GateCommandRunner(new ProcessCommandRunner());
        var host = await HostFixture.Start(extra: b => Compose(b, prs, gate));
        return new WalkEnvironment(host, prs, gate);
    }

    /// <summary>The test composition: the host's defaults with a fake pull request client and the gated command runner.</summary>
    private static void Compose(IShokuninBuilder b, WalkPullRequests prs, GateCommandRunner gate)
    {
        b.Services.AddSingleton<IPullRequestClient>(prs);
        b.Services.AddSingleton<ICommandRunner>(gate);
    }

    public async ValueTask DisposeAsync()
    {
        await Host.DisposeAsync();
        Gate.Dispose();
    }
}
