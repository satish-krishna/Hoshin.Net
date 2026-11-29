using Xunit;

namespace Hoshin.Tests.Unit;

/// <summary>
/// The plan check skips a command argument git ignores (an installed tool, build output). It asks real git, whose
/// <c>check-ignore</c> refuses pathspec magic such as <c>--literal-pathspecs</c>; a fake would hide that.
/// </summary>
public sealed class GitIgnoreQueryTests
{
    [Fact]
    public void IsIgnored_FollowsTheCheckoutsIgnoreRules_WhetherOrNotThePathIsInstalled()
    {
        using var tmp = new TempDir("hoshin-ignore-");
        var repo = Path.Combine(tmp.Path, "web");
        TestGitFixture.InitRepo(repo, new Dictionary<string, string>
        {
            [".gitignore"] = "node_modules/\ndist/\n",
            ["src/greet.mjs"] = "export const greet = () => 'hi';\n",
        });
        TestGitFixture.Write(Path.Combine(repo, "node_modules", "testkit", "run.mjs"), "x\n");

        Assert.True(TestServices.Git.IsIgnored(repo, "node_modules/testkit/run.mjs"));
        Assert.True(TestServices.Git.IsIgnored(repo, "dist/greet.mjs"));
        Assert.False(TestServices.Git.IsIgnored(repo, "src/greet.mjs"));
        Assert.False(TestServices.Git.IsIgnored(repo, "tests/shout.test.mjs"));
    }
}
