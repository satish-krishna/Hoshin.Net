namespace Hoshin.Workflow.Documents;

/// <summary>The one owner of the rule that a review is only as good as the commit it covered: the latest review must name the repository's current head.</summary>
public static class ReviewCoverage
{
    /// <summary>
    /// A problem when <paramref name="latest"/> does not cover <paramref name="head"/> of the repository its header calls <paramref name="repoKey"/>
    /// (no commit recorded for the key, or one the head does not start with), otherwise null.
    /// </summary>
    public static string? Problem(ParsedReviewSection latest, string repoKey, string head)
    {
        ArgumentNullException.ThrowIfNull(latest);
        ArgumentNullException.ThrowIfNull(repoKey);
        ArgumentNullException.ThrowIfNull(head);
        latest.Commits.TryGetValue(repoKey, out var at);
        return string.IsNullOrEmpty(at) || !head.StartsWith(at, StringComparison.Ordinal)
            ? $"the latest review covered {repoKey} at {at ?? "no commit"}, but its branch is now at {head[..Math.Min(7, head.Length)]}: run the review again"
            : null;
    }
}
