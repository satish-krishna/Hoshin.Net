using System.Text.Json.Nodes;
using Hoshin.Tests.Unit;
using Hoshin.Workflow.Engine;
using Hoshin.Workflows.Git;
using Hoshin.Workflows.Steps;
using Xunit;

namespace Hoshin.Tests.Statecharts;

/// <summary>The Red judge against a real <c>dotnet test</c> run on a tiny xUnit product whose stubs are already committed.</summary>
public sealed class JudgeRedRealRunTests : IDisposable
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

    private sealed class Spy : IAllowListedCommandRunner
    {
        public static string Last { get; private set; } = "";

        public AllowListedCommandResult Run(string workingDirectory, IReadOnlyList<string> argv, TimeSpan? timeout = null, IReadOnlyDictionary<string, string>? extraEnv = null)
        {
            var r = new AllowListedCommandRunner().Run(workingDirectory, argv, timeout, extraEnv);
            Last = r.ExitCode + ":" + r.Output;
            return r;
        }
    }

    private readonly TaskLoopFixture _fx;
    private readonly RedJudge _judge;
    private readonly string _head;

    public JudgeRedRealRunTests()
    {
        _fx = new TaskLoopFixture(
            plan => plan.Replace("\"test\": [\"dotnet\", \"test\", \"tests/GreeterTests.cs\"]", "\"test\": [\"dotnet\", \"test\"]", StringComparison.Ordinal),
            new Dictionary<string, string>
            {
                ["textkit.csproj"] = Project,
                [".gitignore"] = "bin/\nobj/\n",
                ["src/Greeter.cs"] = TaskLoopFixture.StubSource + "\n",
            });
        _judge = new RedJudge(new Reconcile(_fx.Git), _fx.Git, TestServices.PlanReader, new TaskCommits(_fx.Client), new Spy());
        _head = _fx.CheckoutChangeBranch();
    }

    public void Dispose() => _fx.Dispose();

    private Hoshin.Workflows.Activities.ActivityResult Judge(string testSource)
    {
        TestGitFixture.Write(Path.Combine(_fx.Product, "tests/GreeterTests.cs"), testSource);
        var ctx = _fx.Context("judgeRed", runHead: _head, extra: new JsonObject { ["kata"] = new JsonObject { ["key"] = "greeting-scaffold-0-0-5", ["exitCode"] = 0, ["asked"] = false } });
        return _judge.Judge(ctx);
    }

    [Fact]
    public void A_test_failing_at_runtime_against_a_stub_is_Red_and_build_output_is_ignored()
    {
        var result = Judge("using Xunit;\npublic class GreeterTests { [Fact] public void Greets() => Assert.Equal(\"Hello Ann\", new Demo.Greeter().Greet(\"Ann\")); }\n");

        Assert.Contains("NotImplementedException", Spy.Last, StringComparison.Ordinal);
        Assert.Equal("red.observed", result.Event);
        Assert.Equal(["tests/GreeterTests.cs"], TestGitFixture.Git(_fx.Product, "show", "--name-only", "--format=", "HEAD").Split('\n'));
    }

    [Fact]
    public void A_test_calling_an_undeclared_member_is_not_Red()
    {
        var result = Judge("using Xunit;\npublic class GreeterTests { [Fact] public void Shouts() => Assert.Equal(\"HI\", new Demo.Greeter().Shout(\"hi\")); }\n");

        Assert.Equal("red.failed", result.Event);
        Assert.Contains(result.Payload!["problems"]!.AsArray(), n => n!.GetValue<string>().Contains("CS1061", StringComparison.Ordinal));
        Assert.Contains("CS1061", Spy.Last, StringComparison.Ordinal);
    }
}
