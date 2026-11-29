using System.Text.Json;
using Hoshin.Workflow.Driver;
using Hoshin.Workflow.Engine;
using Hoshin.Workflow.Git;
using Hoshin.Workflow.Hosting;
using Xunit;

namespace Hoshin.Tests.Unit.Driver;

/// <summary>The harness-neutral driver takes a change from start to published pull request with no harness involved.</summary>
public sealed class HoshinDriverTests
{
    private static readonly DecidedBy Engineer = new("pat", "test");

    [Fact]
    public async Task Driver_TakesASingleRepoChange_FromStartToPublishedPullRequest()
    {
        using var project = DriverProject.Create();
        var agent = new ScriptedAgent();

        var (finished, transcript) = await project.RunToEnd(agent, d => d.Allowed.Contains(DecisionKind.Accept) ? new Accept() : new Approve("ship it"));

        Assert.True(finished.Success, $"{finished.Outcome}\n{transcript}");
        Assert.Equal([Role.Intent, Role.Spec, Role.Plan, Role.Implement, Role.Review], agent.Done);
        Assert.Equal(1, project.PullRequests.OpenNewCalls);
        var log = project.Git("log", "--format=%s%n%b", "HEAD");
        Assert.Contains("test(", log, StringComparison.Ordinal);
        Assert.Contains("Plan-Task: T1", log, StringComparison.Ordinal);
        Assert.Contains("checks passed", transcript, StringComparison.Ordinal);
        Assert.Contains("published", transcript, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Driver_StaysFinished_AfterPublishing()
    {
        using var project = DriverProject.Create();
        await project.RunToEnd(new ScriptedAgent(), d => d.Allowed.Contains(DecisionKind.Accept) ? new Accept() : new Approve(""));

        var again = await project.Driver.NextAsync(project.Change!);

        var finished = Assert.IsType<Finished>(again);
        Assert.True(finished.Success);
        Assert.Equal(1, project.PullRequests.OpenNewCalls);
    }

    [Fact]
    public async Task Submit_ReturnsTheSameWorkWithProblems_WhenTheDocumentIsInvalid()
    {
        using var project = DriverProject.Create();
        var agent = new ScriptedAgent { WriteBrokenPlanFirst = true };

        var (finished, transcript) = await project.RunToEnd(agent, d => d.Allowed.Contains(DecisionKind.Accept) ? new Accept() : new Approve(""));

        Assert.True(finished.Success, $"{finished.Outcome}\n{transcript}");
        Assert.Equal(2, agent.Done.Count(r => r == Role.Plan));
        Assert.Contains("R9.9", transcript, StringComparison.Ordinal);
    }

    /// <summary>
    /// D14 / REAL-RUN-1: plans that died in the build are refused back to their author at the drafting Stop instead. F8
    /// named paths from the app's folder rather than the repository's root; F6 declared no test for a task that changed
    /// one. Neither costs an attempt.
    /// </summary>
    [Theory]
    [InlineData(
        """ "repo": "app", "kind": "red-green", "creates": ["test/shout.test.mjs"], "updates": ["lib/greet.mjs"], "test": ["node", "--test", "tests/shout.test.mjs"], """,
        "task T1 updates `lib/greet.mjs`, which is not on the base branch main",
        "task T1 test command names `tests/shout.test.mjs`, which is not on the base branch main and is not a path the task creates")]
    [InlineData(
        """ "repo": "app", "kind": "no-test", "creates": ["test/shout.test.mjs"], "updates": ["src/greet.mjs"], """,
        "task T1 is no-test, but `test/shout.test.mjs` is a test path",
        "")]
    [InlineData(
        """ "repo": "app", "kind": "red-green", "creates": ["test/shout.test.mjs", "src/greet.mjs"], "test": ["node", "--test", "test/shout.test.mjs"], """,
        "task T1 creates `src/greet.mjs`, which is already on the base branch main",
        "")]
    public async Task Submit_RefusesAPlanWhosePathsDoNotHoldOnTheBase_BeforeAnyAttempt(string fields, string problem, string alsoProblem)
    {
        using var project = DriverProject.Create();
        var agent = new ScriptedAgent { FirstPlanTaskFields = fields };

        var (finished, transcript) = await project.RunToEnd(agent, d => d.Allowed.Contains(DecisionKind.Accept) ? new Accept() : new Approve(""));

        Assert.True(finished.Success, $"{finished.Outcome}\n{transcript}");
        Assert.Equal(2, agent.Done.Count(r => r == Role.Plan));
        Assert.Equal(1, agent.Done.Count(r => r == Role.Implement));
        Assert.Contains(problem, transcript, StringComparison.Ordinal);
        Assert.Contains(alsoProblem, transcript, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Submit_RetriesTheTask_WhenRedIsNotObserved()
    {
        using var project = DriverProject.Create();
        var agent = new ScriptedAgent { SkipTestOnFirstAttempt = true };

        var (finished, transcript) = await project.RunToEnd(agent, d => d.Allowed.Contains(DecisionKind.Accept) ? new Accept() : new Approve(""));

        Assert.True(finished.Success, $"{finished.Outcome}\n{transcript}");
        Assert.Equal(2, agent.Done.Count(r => r == Role.Implement));
        Assert.Contains("task refused", transcript, StringComparison.Ordinal);
    }

    /// <summary>
    /// F4 / REAL-RUN-1: a task that used up its attempts stopped the change for good; the stop read like a finished
    /// change and nothing could restart the task. Now it waits on the engineer, and a retry gives it a fresh budget.
    /// </summary>
    [Fact]
    public async Task Retry_RestartsATaskThatUsedUpItsAttempts_WithAFreshBudget()
    {
        using var project = DriverProject.Create();
        var agent = new ScriptedAgent { SkipTestThroughAttempt = 4 };
        HumanDecision? stopped = null;

        var (finished, transcript) = await project.RunToEnd(agent, d =>
        {
            if (d.Allowed.Contains(DecisionKind.Retry))
            {
                Assert.True(stopped is null, $"T1 stopped again after the retry, so its budget was not fresh: {d.Summary}");
                stopped = d;
                return new RetryTask("T1");
            }

            return d.Allowed.Contains(DecisionKind.Accept) ? new Accept() : new Approve("");
        });

        Assert.True(finished.Success, $"{finished.Outcome}\n{transcript}");
        Assert.NotNull(stopped);
        Assert.Contains("T1 failed 3 attempts", stopped.Summary, StringComparison.Ordinal);
        Assert.Contains(DecisionKind.Reopen, stopped.Allowed);
        Assert.Equal(5, agent.Done.Count(r => r == Role.Implement));
        Assert.Contains("T1 restarts", transcript, StringComparison.Ordinal);
    }

    /// <summary>D15: abandoning finishes the change unsuccessfully, discards its copy and branch, and names the tip that brings it back.</summary>
    [Fact]
    public async Task Abandon_DiscardsTheChange_AndFinishesIt()
    {
        using var project = DriverProject.Create();
        var change = await project.Start();
        var tip = project.Git("rev-parse", "HEAD").Trim();
        var copy = change.CheckoutRoot;

        var finished = Assert.IsType<Finished>(await project.Driver.DecideAsync(change, new AbandonChange(), Engineer));

        Assert.False(finished.Success);
        Assert.Contains("is abandoned", finished.Outcome, StringComparison.Ordinal);
        Assert.Contains(tip, finished.Outcome, StringComparison.Ordinal);
        Assert.False(Directory.Exists(copy), "the copy was kept");
        Assert.Empty(await project.Driver.ListOpenAsync(new WorkspaceRef(project.Repo)));
        var gone = await Assert.ThrowsAsync<Hoshin.Workflow.Common.CouldNotRunException>(() => project.Driver.DecideAsync(change, new AbandonChange(), Engineer));
        Assert.Contains("is not in a git checkout", gone.Message, StringComparison.Ordinal);
    }

    /// <summary>D14's appeal: the engineer overrides a task that used up its attempts, and the change goes on through checks and review.</summary>
    [Fact]
    public async Task Override_LogsAStoppedTasksWorkAsItIs_AndTheChangeGoesOn()
    {
        using var project = DriverProject.Create();
        var agent = new ScriptedAgent { SkipTestThroughAttempt = 3 };
        HumanDecision? stopped = null;

        var (finished, transcript) = await project.RunToEnd(agent, d =>
        {
            if (d.Allowed.Contains(DecisionKind.Override) && stopped is null)
            {
                stopped = d;
                return new OverrideTask("T1", "the test lives in another task");
            }

            return d.Allowed.Contains(DecisionKind.Accept) ? new Accept() : new Approve("");
        });

        Assert.True(finished.Success, $"{finished.Outcome}\n{transcript}");
        Assert.NotNull(stopped);
        Assert.Contains("override it to log its work as it is", stopped.Summary, StringComparison.Ordinal);
        Assert.Equal(3, agent.Done.Count(r => r == Role.Implement));
        Assert.Contains("T1 is logged as overridden by the engineer", transcript, StringComparison.Ordinal);
    }

    /// <summary>
    /// F7 / REAL-RUN-1: reopening and accepting the plan again after a failed attempt moved HEAD with hoshin's own
    /// commits, and the head guard failed the next attempt as "HEAD moved outside the workflow". Now the accepted plan
    /// restarts every unfinished task from the new HEAD, as attempt 1 of a fresh budget.
    /// </summary>
    [Fact]
    public async Task Reopen_AfterAFailedAttempt_RestartsTheTaskFromTheNewHead()
    {
        using var project = DriverProject.Create();
        var agent = new ScriptedAgent { SkipTestOnFirstAttempt = true };
        var change = await project.Start();
        var transcript = new System.Text.StringBuilder();
        var turn = await project.Driver.NextAsync(change);
        var reopened = false;
        AgentWork? resumed = null;
        for (var i = 0; i < 30 && turn is not Finished; i++)
        {
            transcript.AppendLine(turn.ToString());
            switch (turn)
            {
                case AgentWork { Role: Role.Implement, Attempt: 2 } when !reopened:
                    reopened = true;
                    turn = await project.Driver.DecideAsync(change, new Reopen(WorkflowDocument.Plan), Engineer);
                    break;
                case AgentWork work:
                    if (reopened && work.Role == Role.Implement)
                    {
                        resumed ??= work;
                    }

                    agent.Do(work);
                    turn = await project.Driver.SubmitAsync(change, work.Id);
                    break;
                case HumanDecision d:
                    turn = await project.Driver.DecideAsync(change, d.Allowed.Contains(DecisionKind.Accept) ? new Accept() : new Approve(""), Engineer);
                    break;
            }
        }

        var finished = Assert.IsType<Finished>(turn);
        Assert.True(finished.Success, $"{finished.Outcome}\n{transcript}");
        Assert.True(reopened, transcript.ToString());
        Assert.NotNull(resumed);
        Assert.Empty(resumed.Feedback);
        Assert.DoesNotContain("HEAD moved", transcript.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Submit_IsRefused_ForWorkThatIsNoLongerCurrent()
    {
        using var project = DriverProject.Create();
        var change = await project.Start();
        var work = Assert.IsType<AgentWork>(await project.Driver.NextAsync(change));

        var stale = work.Id with { Nonce = "stale" };

        await Assert.ThrowsAsync<DriverRefusedException>(() => project.Driver.SubmitAsync(change, stale));
    }

    [Fact]
    public async Task Decide_IsRefused_WhenTheChangeIsNotAwaitingThatDecision()
    {
        using var project = DriverProject.Create();
        var change = await project.Start();
        Assert.IsType<AgentWork>(await project.Driver.NextAsync(change));

        var refused = await Assert.ThrowsAsync<DriverRefusedException>(() => project.Driver.DecideAsync(change, new Approve(""), Engineer));

        Assert.Contains("does not apply now", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Decline_RunsAFixTask_ThenAsksForApprovalAgain()
    {
        using var project = DriverProject.Create();
        var agent = new ScriptedAgent();
        var declined = false;

        var (finished, transcript) = await project.RunToEnd(agent, d =>
        {
            if (d.Allowed.Contains(DecisionKind.Accept))
            {
                return new Accept();
            }

            if (!declined)
            {
                declined = true;
                return new Decline("shout must also work for an empty name");
            }

            return new Approve("");
        });

        Assert.True(finished.Success, $"{finished.Outcome}\n{transcript}");
        Assert.True(agent.Done.Count(r => r == Role.Implement) >= 2, transcript);
    }

    [Fact]
    public async Task Reject_ClosesTheChange_FromTheIntentDecision()
    {
        using var project = DriverProject.Create();
        var change = await project.Start();
        var work = Assert.IsType<AgentWork>(await project.Driver.NextAsync(change));
        new ScriptedAgent().Do(work);
        var decision = Assert.IsType<HumanDecision>(await project.Driver.SubmitAsync(change, work.Id));
        Assert.Contains(DecisionKind.Reject, decision.Allowed);

        var after = await project.Driver.DecideAsync(change, new Reject(), Engineer);

        Assert.IsType<Finished>(after);
        Assert.Contains(after.Happened, h => h.Detail.Contains("rejected", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Reopen_ReturnsTheLatestAcceptedDocumentToDraft()
    {
        using var project = DriverProject.Create();
        var agent = new ScriptedAgent();
        var change = await project.Start();
        for (var i = 0; i < 2; i++)
        {
            var work = Assert.IsType<AgentWork>(await project.Driver.NextAsync(change));
            agent.Do(work);
            Assert.IsType<HumanDecision>(await project.Driver.SubmitAsync(change, work.Id));
            await project.Driver.DecideAsync(change, new Accept(), Engineer);
        }

        var after = await project.Driver.DecideAsync(change, new Reopen(), Engineer);

        Assert.Contains(after.Happened, h => h.Detail.Contains("spec is reopened", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Decline_IsRefused_WithoutAReason()
    {
        using var project = DriverProject.Create();
        var asked = false;
        var refusal = "";

        var (finished, transcript) = await project.RunToEnd(new ScriptedAgent(), d =>
        {
            if (d.Allowed.Contains(DecisionKind.Accept))
            {
                return new Accept();
            }

            if (!asked)
            {
                asked = true;
                refusal = Assert.ThrowsAsync<DriverRefusedException>(() => project.Driver.DecideAsync(project.Change!, new Decline("  "), Engineer)).GetAwaiter().GetResult().Message;
            }

            return new Approve("");
        });

        Assert.True(finished.Success, transcript);
        Assert.Contains("requires a reason", refusal, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ListOpen_FindsAChange_OnceItsIntentIsDrafted()
    {
        using var project = DriverProject.Create();
        var change = await project.Start();
        var work = Assert.IsType<AgentWork>(await project.Driver.NextAsync(change));
        new ScriptedAgent().Do(work);
        Assert.IsType<HumanDecision>(await project.Driver.SubmitAsync(change, work.Id));

        var open = await project.Driver.ListOpenAsync(new WorkspaceRef(project.Repo));

        Assert.True(open.Any(c => c.Change == change.Change), $"started {change}; listed: {string.Join("; ", open)}");
    }

    [Fact]
    public async Task Start_IsRefused_WithoutAName()
    {
        using var project = DriverProject.Create();

        await Assert.ThrowsAsync<DriverRefusedException>(() => project.Driver.StartAsync(new StartRequest(new WorkspaceRef(project.Repo), "")));
    }

    /// <summary>A single-repo hoshin project with a node test suite, a bare remote and a recording PR client.</summary>
    internal sealed class DriverProject : IDisposable
    {
        private const int MaxTurns = 40;
        private readonly TempDir _temp;

        private DriverProject(TempDir temp, string repo, RecordingPullRequests prs, IHoshinDriver driver)
        {
            _temp = temp;
            Repo = repo;
            PullRequests = prs;
            Driver = driver;
        }

        public string Repo { get; }

        public RecordingPullRequests PullRequests { get; }

        public IHoshinDriver Driver { get; }

        public ChangeRef? Change { get; private set; }

        public static DriverProject Create()
        {
            var temp = new TempDir("hoshin-driver-");
            var repo = Path.Combine(temp.Path, "ws", "greeter");
            TestGitFixture.InitRepo(repo, new Dictionary<string, string>
            {
                [".hoshin.json"] = JsonSerializer.Serialize(new
                {
                    version = 1,
                    layout = "single-repo",
                    systems = new Dictionary<string, object> { ["shop"] = new { apps = new Dictionary<string, string> { ["app"] = "." } } },
                    hooks = new Dictionary<string, object> { ["build.finish"] = new[] { new { id = "unit", run = new[] { "node", "--test" } } } },
                }) + "\n",
                ["package.json"] = "{ \"name\": \"greeter\", \"type\": \"module\", \"private\": true }\n",
                ["src/greet.mjs"] = "export const greet = (name) => `Hello, ${name}`;\n",
                ["test/greet.test.mjs"] = """
                    import test from 'node:test';
                    import assert from 'node:assert/strict';
                    import { greet } from '../src/greet.mjs';
                    test('greet', () => { assert.equal(greet('Ada'), 'Hello, Ada'); });
                    """,
            });
            var prs = new RecordingPullRequests();
            var services = new HoshinServices(TestServices.SchemaValidator, TestServices.CommandRunner, TestServices.Git, prs, TestServices.Time, TestServices.FileSystem);
            return new DriverProject(temp, repo, prs, services.CreateDriver(new HoshinDriverOptions()));
        }

        public async Task<ChangeRef> Start()
        {
            Change = await Driver.StartAsync(new StartRequest(new WorkspaceRef(Repo), "add-shout"));
            return Change;
        }

        public string Git(params string[] args) => TestGitFixture.Git(Change?.CheckoutRoot ?? Repo, args);

        /// <summary>Plays the host loop: the agent does every piece of work, <paramref name="decide"/> answers every decision.</summary>
        public async Task<(Finished Finished, string Transcript)> RunToEnd(ScriptedAgent agent, Func<HumanDecision, Decision> decide)
        {
            var change = Change ?? await Start();
            var transcript = new System.Text.StringBuilder();
            var turn = await Driver.NextAsync(change);
            for (var i = 0; i < MaxTurns; i++)
            {
                transcript.AppendLine(Describe(turn));
                switch (turn)
                {
                    case Finished finished:
                        return (finished, transcript.ToString());
                    case AgentWork work:
                        agent.Do(work);
                        turn = await Driver.SubmitAsync(change, work.Id);
                        break;
                    case HumanDecision decision:
                        turn = await Driver.DecideAsync(change, decide(decision), Engineer);
                        break;
                    default:
                        throw new InvalidOperationException($"unknown turn {turn}");
                }
            }

            throw new InvalidOperationException($"the change did not finish in {MaxTurns} turns:\n{transcript}");
        }

        private static string Describe(Turn turn)
        {
            var happened = string.Concat(turn.Happened.Select(h => $"\n  {h.What}: {h.Detail}"));
            return turn switch
            {
                AgentWork w => $"work {w.Role} {w.Id.Task} attempt {w.Attempt}{string.Concat(w.Feedback.Select(f => $"\n  feedback: {f}"))}{happened}",
                HumanDecision d => $"decide [{string.Join(", ", d.Allowed)}]: {d.Summary}{happened}",
                Finished f => $"finished {f.Success}: {f.Outcome}{happened}",
                _ => turn.ToString(),
            };
        }

        public void Dispose() => _temp.Dispose();
    }

    internal sealed class RecordingPullRequests : IPullRequestClient
    {
        private readonly Dictionary<string, PullRequestRef> _opened = new(StringComparer.Ordinal);

        public int OpenNewCalls { get; private set; }

        public string? HostOf(string remoteUrl) => "github";

        public string? SignInProblem(string cwd, string? host) => null;

        public PullRequestRef? OpenPullRequest(string cwd, string branch) =>
            _opened.TryGetValue($"{Path.GetFileName(cwd)}:{branch}", out var existing) ? existing : null;

        public OpenPullRequestResult OpenNew(string cwd, OpenPullRequestInput pr)
        {
            OpenNewCalls++;
            var created = new PullRequestRef($"https://example.test/{Path.GetFileName(cwd)}/pull/{OpenNewCalls}", OpenNewCalls);
            _opened[$"{Path.GetFileName(cwd)}:{pr.Head}"] = created;
            return new OpenPullRequestResult(created, null);
        }

        public string? StateOf(string cwd, string url) => PullRequestStates.Open;
    }
}
