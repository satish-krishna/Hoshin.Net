using Hoshin.Workflow.Git;
using Xunit;

namespace Hoshin.Tests.Unit;

/// <summary>
/// The scaffold judge accepts only added lines. It asks real git for them, so a file whose line endings were rewritten
/// (LF to CRLF, as happens on Windows with <c>core.autocrlf=false</c>) must not count every line as added.
/// </summary>
public sealed class GitAddedLinesTests
{
    private const string Original = "line one\nline two\nline three\n";

    [Fact]
    public void A_line_ending_rewrite_adds_nothing_and_an_inserted_line_adds_only_itself()
    {
        using var tmp = new TempDir("hoshin-added-");
        var repo = Path.Combine(tmp.Path, "app");
        TestGitFixture.InitRepo(repo, new Dictionary<string, string> { ["src/a.txt"] = Original });
        TestGitFixture.Git(repo, "config", "core.autocrlf", "false");
        var file = Path.Combine(repo, "src", "a.txt");
        var git = new ProcessGitClient(new ProcessCommandRunner());

        File.WriteAllText(file, Original.Replace("\n", "\r\n", StringComparison.Ordinal));
        var rewritten = git.AddedLines(repo, "HEAD", "src/a.txt");

        File.WriteAllText(file, "line one\r\nnew line\r\nline two\r\nline three\r\n");
        var inserted = git.AddedLines(repo, "HEAD", "src/a.txt");

        Assert.Empty(rewritten);
        Assert.Equal([2], inserted);
    }
}
