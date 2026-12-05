using System.Text.Json.Nodes;
using Hoshin.Tests.Unit;
using Hoshin.Workflows.Activities;
using Hoshin.Workflows.Git;
using Hoshin.Workflows.Steps;
using Xunit;

namespace Hoshin.Tests.Statecharts;

/// <summary>The judge after the review run: it validates build/review.md, commits it on the master branch, and routes on the latest review's findings.</summary>
public sealed class JudgeReviewStepTests : IDisposable
{
    private const string Key = "greeting-scaffold-0-0-5";
    private const string ReviewPath = TaskLoopFixture.ChangeDir + "/build/review.md";

    private readonly TaskLoopFixture _fx = new();
    private readonly ReviewJudge _judge;

    public JudgeReviewStepTests()
    {
        _fx.CheckoutChangeBranch();
        _judge = new ReviewJudge(new Reconcile(_fx.Git), _fx.Git, _fx.Client, TestServices.ReviewReader, TestServices.PlanReader);
    }

    private string Tip() => _fx.Git.Tip(_fx.Product, TaskLoopFixture.Branch)!;

    public void Dispose() => _fx.Dispose();

    private string Review(params (string Id, string Severity)[] findings) => ReviewAt(Tip()[..7], findings);

    private static string ReviewAt(string commit, params (string Id, string Severity)[] findings)
    {
        var text = "```jsonc\n{ \"layout\": 2 }\n```\n\n# Review findings\n\n## Review 1\n\n```jsonc\n{ \"review\": 1, \"reviewed_at\": \"2026-12-04\", \"commits\": { \"app\": \"" + commit + "\" } }\n```\n";
        foreach (var (id, severity) in findings)
        {
            text += $"\n### {id}\n\n```jsonc\n{{ \"id\": \"{id}\", \"severity\": \"{severity}\", \"file\": \"src/Greeter.cs\", \"line\": 4 }}\n```\n\nTitle of {id}.\n";
        }

        return text;
    }

    private void WriteReview(string text) => TestGitFixture.Write(Path.Combine(_fx.Master, ReviewPath), text);

    private ActivityContext Context() =>
        _fx.Context("judgeReview", 0, 0, _fx.Git.Tip(_fx.Product, "main"), new JsonObject { ["kata"] = new JsonObject { ["key"] = Key, ["exitCode"] = 0 } });

    private int MasterCommits() => int.Parse(TestGitFixture.Git(_fx.Master, "rev-list", "--count", "HEAD"), System.Globalization.CultureInfo.InvariantCulture);

    private static string[] ProblemsOf(ActivityResult r) => [.. r.Payload!["problems"]!.AsArray().Select(n => n!.GetValue<string>())];

    [Fact]
    public void Drift_at_review_or_publish_raises_changedAfterAccept()
    {
        WriteReview(Review());
        var ctx = Context();
        _fx.EditPlanByHand();
        var before = MasterCommits();

        var result = _judge.Judge(ctx);

        Assert.Equal("draft.changedAfterAccept", result.Event);
        Assert.Equal(Key, result.Payload!["judgedKey"]!.GetValue<string>());
        Assert.Equal(before, MasterCommits());
    }

    [Fact]
    public void Review_commits_only_on_masterBranch()
    {
        WriteReview(Review());
        TestGitFixture.Git(_fx.Master, "checkout", "-q", "-b", "elsewhere");
        var before = MasterCommits();

        var ex = Assert.Throws<InvalidOperationException>(() => _judge.Judge(Context()));

        Assert.Contains("elsewhere", ex.Message, StringComparison.Ordinal);
        Assert.Equal(before, MasterCommits());
    }

    [Fact]
    public void Clean_review_routes_to_publish()
    {
        WriteReview(Review());
        var before = MasterCommits();

        var result = _judge.Judge(Context());

        Assert.Equal("review.clean", result.Event);
        Assert.Empty(ProblemsOf(result));
        Assert.Equal(Key, result.Payload!["judgedKey"]!.GetValue<string>());
        Assert.Equal(before + 1, MasterCommits());
        Assert.Equal("main", TestGitFixture.Git(_fx.Master, "symbolic-ref", "--short", "HEAD"));
        Assert.NotNull(_fx.Git.BlobAt(_fx.Master, "main", ReviewPath));
    }

    [Fact]
    public void Any_finding_is_findings()
    {
        WriteReview(Review(("F1", "low"), ("F2", "medium")));

        var result = _judge.Judge(Context());

        Assert.Equal("review.findings", result.Event);
        Assert.Equal(["F1: Title of F1.", "F2: Title of F2."], ProblemsOf(result));
        Assert.Equal(Key, result.Payload!["judgedKey"]!.GetValue<string>());
    }

    [Fact]
    public void High_finding_is_high()
    {
        WriteReview(Review(("F1", "low"), ("F2", "high")));

        var result = _judge.Judge(Context());

        Assert.Equal("review.high", result.Event);
        Assert.Equal(2, ProblemsOf(result).Length);
        Assert.Equal(Key, result.Payload!["judgedKey"]!.GetValue<string>());
    }

    [Fact]
    public void Invalid_review_is_step_error()
    {
        WriteReview("# not a review\n");
        var before = MasterCommits();

        Assert.Throws<InvalidOperationException>(() => _judge.Judge(Context()));

        Assert.Equal(before, MasterCommits());
    }

    [Fact]
    public void Invalid_review_text_is_bounded()
    {
        var many = ReviewAt("1234567");
        for (var i = 1; i <= 40; i++)
        {
            many += $"\n### F{i}\n\n```jsonc\n{{ \"id\": \"F{i}\", \"file\": \"src/Greeter.cs\", \"line\": 4 }}\n```\n\nTitle.\n";
        }

        WriteReview(many);

        var ex = Assert.Throws<InvalidOperationException>(() => _judge.Judge(Context()));

        Assert.True(ex.Message.Length < 500, ex.Message);
    }

    [Fact]
    public void A_review_of_an_older_tip_is_step_error_and_is_not_committed()
    {
        WriteReview(Review());
        _fx.CommitStep("T1", TaskCommits.Work);
        var before = MasterCommits();

        var ex = Assert.Throws<InvalidOperationException>(() => _judge.Judge(Context()));

        Assert.Contains("run the review again", ex.Message, StringComparison.Ordinal);
        Assert.Contains("app", ex.Message, StringComparison.Ordinal);
        Assert.Equal(before, MasterCommits());
    }

    [Fact]
    public void A_review_that_names_no_commit_for_the_repository_is_step_error()
    {
        WriteReview(Review().Replace("\"app\"", "\"other\"", StringComparison.Ordinal));

        var ex = Assert.Throws<InvalidOperationException>(() => _judge.Judge(Context()));

        Assert.Contains("no commit", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_review_of_the_full_tip_routes_normally()
    {
        WriteReview(ReviewAt(Tip()));

        Assert.Equal("review.clean", _judge.Judge(Context()).Event);
    }

    [Fact]
    public void Missing_review_is_step_error()
    {
        Assert.Throws<InvalidOperationException>(() => _judge.Judge(Context()));
    }

    [Fact]
    public void Review_is_committed_once_and_the_outcome_repeats()
    {
        WriteReview(Review(("F1", "high")));

        var first = _judge.Judge(Context());
        var afterFirst = MasterCommits();
        var second = _judge.Judge(Context());

        Assert.Equal("review.high", first.Event);
        Assert.Equal("review.high", second.Event);
        Assert.Equal(ProblemsOf(first), ProblemsOf(second));
        Assert.Equal(Key, second.Payload!["judgedKey"]!.GetValue<string>());
        Assert.Equal(afterFirst, MasterCommits());
    }

    [Fact]
    public void A_newer_review_is_committed_again()
    {
        WriteReview(Review(("F1", "high")));
        _judge.Judge(Context());
        var afterFirst = MasterCommits();
        WriteReview(Review());

        var result = _judge.Judge(Context());

        Assert.Equal("review.clean", result.Event);
        Assert.Equal(afterFirst + 1, MasterCommits());
    }
}
