using Xunit;

namespace Hoshin.Tests.Unit;

/// <summary>
/// The plan and fix skills have the drafted plan reviewed by a fresh subagent before handing it over (D14, second layer).
/// The section lives in both procedures, word for word, because the driver loads only <c>procedure.md</c> per role.
/// </summary>
public sealed class PlanReviewProcedureTests
{
    private static readonly string RepoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    [Fact]
    public void PlanAndFix_CarryTheSameReviewSection()
    {
        var plan = Section(Read("plan"), "Have the plan reviewed");
        var fix = Section(Read("fix"), "Have the plan reviewed");
        Assert.Equal(plan, fix);
        Assert.Contains("fresh subagent", plan, StringComparison.Ordinal);
        Assert.Contains("**The test proves the scenario:**", plan, StringComparison.Ordinal);
        Assert.Contains("**Red is observable as the kind says:**", plan, StringComparison.Ordinal);
        Assert.Contains("**The test command runs:**", plan, StringComparison.Ordinal);
        Assert.Contains("**Coverage:**", plan, StringComparison.Ordinal);
        Assert.Contains("`high`", plan, StringComparison.Ordinal);
        Assert.Contains("`low`", plan, StringComparison.Ordinal);
        Assert.Contains("two review rounds", plan, StringComparison.Ordinal);
    }

    // The Stop hook waits only for a build subagent; a reviewer left running in the background while the author ends its
    // turn would let the unreviewed draft be committed.
    [Fact]
    public void ReviewSection_TellsTheAuthorToWaitForTheReviewer()
    {
        var section = Section(Read("plan"), "Have the plan reviewed");
        Assert.Contains("Wait for the reviewer's report before you do anything else; do not end your turn while it runs.", section, StringComparison.Ordinal);
    }

    // The refusal reaches the author as "cannot be committed yet:" (hooks) or "not accepted:" (driver), never as "the
    // plan's checks", which reads like the review list itself.
    [Fact]
    public void ReviewSection_NamesTheRefusalAsTheAuthorSeesIt()
    {
        var section = Section(Read("plan"), "Have the plan reviewed");
        Assert.DoesNotContain("the plan's checks", section, StringComparison.Ordinal);
        Assert.Contains("refused with a list of problems", section, StringComparison.Ordinal);
    }

    // A scenario with no covering task neither fails a verdict nor proves nothing, so the severity rule must name it.
    [Fact]
    public void ReviewSection_GradesAnUncoveredScenarioHigh()
    {
        var section = Section(Read("plan"), "Have the plan reviewed");
        Assert.Contains("or a scenario has no covering task", section, StringComparison.Ordinal);
        Assert.Contains("a task that only supports a scenario does not cover it", section, StringComparison.Ordinal);
    }

    // On the full track only the plan is the author's to change; on the light track the spec is too.
    [Fact]
    public void ReviewSection_FixesFindingsInTheDocumentsBeingWritten()
    {
        var section = Section(Read("plan"), "Have the plan reviewed");
        Assert.Contains("Fix every `high` finding in the documents you are writing", section, StringComparison.Ordinal);
        Assert.Contains("a document you may not change stays open for the engineer", section, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("plan")]
    [InlineData("fix")]
    public void Procedure_HandsOverAfterTheReview_WithTheReviewSummary(string role)
    {
        var text = Read(role);
        var review = text.IndexOf("\n## Have the plan reviewed\n", StringComparison.Ordinal);
        var handover = text.IndexOf("\n## Handing over\n", StringComparison.Ordinal);
        Assert.True(review > 0, "review section missing");
        Assert.True(handover > review, "Handing over must come after the review section");
        Assert.Contains("with the review summary", Section(text, "Handing over"), StringComparison.Ordinal);
    }

    [Fact]
    public void FixProcedure_NoLongerHandsOverInsideDraftingGuidance()
    {
        Assert.DoesNotContain("3. Present a short summary", Read("fix"), StringComparison.Ordinal);
    }

    private static string Read(string role) =>
        File.ReadAllText(Path.Combine(RepoRoot, "skills", role, "procedure.md")).Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string Section(string text, string heading)
    {
        var lines = text.Split('\n');
        var start = Array.IndexOf(lines, $"## {heading}");
        if (start < 0)
        {
            Assert.Fail($"Heading '## {heading}' not found.");
        }

        var end = start + 1;
        while (end < lines.Length && !lines[end].StartsWith("## ", StringComparison.Ordinal))
        {
            end++;
        }

        return string.Join('\n', lines[start..end]);
    }
}
