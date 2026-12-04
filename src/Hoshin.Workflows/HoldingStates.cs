namespace Hoshin.Workflows;

/// <summary>The states of <c>hoshin-light</c> in which a change holds its product repository. The repository lock and the chart both read this set.</summary>
public static class HoldingStates
{
    /// <summary>From <c>awaitingRepos</c> through <c>publish</c>, including <c>buildStuck</c>, which keeps the hold while the engineer decides.</summary>
    public static readonly IReadOnlySet<string> Light = new HashSet<string>(StringComparer.Ordinal)
    {
        "awaitingRepos", "taskStart", "scaffold", "judgeScaffold", "writeTests", "judgeRed", "implement", "judgeGreen", "buildStuck", "review", "judgeReview", "publish",
    };
}
