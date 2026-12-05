using Hoshin.Workflow.Engine;
using Hoshin.Workflows.Steps;
using Xunit;

namespace Hoshin.Tests.Statecharts;

/// <summary>The one bounded failure text the scaffold, Red and Green judges write from command output.</summary>
public sealed class CommandFailureTests
{
    private static readonly string[] Argv = ["dotnet", "test", "tests/GreeterTests.cs"];

    [Fact]
    public void Output_is_squashed_and_capped_at_400_characters()
    {
        var result = new AllowListedCommandResult(1, "line one\n\n   line two\n" + new string('x', 2000), false, TimeSpan.Zero);

        var text = CommandFailure.Describe(Argv, result, TimeSpan.FromMinutes(1), "does not pass");

        Assert.StartsWith("`dotnet test tests/GreeterTests.cs` does not pass: line one line two xxx", text, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', text);
        Assert.True(text.Length < 460, text.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.EndsWith("…", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_timeout_says_how_long_the_command_ran()
    {
        var result = new AllowListedCommandResult(-1, "partial output", true, TimeSpan.FromMinutes(10));

        var text = CommandFailure.Describe(Argv, result, TimeSpan.FromMinutes(10), "does not pass");

        Assert.Equal("`dotnet test tests/GreeterTests.cs` timed out after 600s", text);
    }
}
