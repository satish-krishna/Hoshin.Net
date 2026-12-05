using System.Text.Json.Nodes;
using Hoshin.Tests.Unit;
using Hoshin.Workflows.Steps;
using Xunit;

namespace Hoshin.Tests.Statecharts;

/// <summary>Task start: begin each task where git says it stands, after reconciling and making sure the change branch exists.</summary>
public sealed class TaskStartStepTests : IDisposable
{
    private readonly TaskLoopFixture _fx = new();
    private readonly TaskStarter _starter;

    public TaskStartStepTests()
    {
        _starter = new TaskStarter(new Hoshin.Workflows.Git.Reconcile(_fx.Git), _fx.Git, TestServices.PlanReader, new TaskCommits(_fx.Client));
    }

    public void Dispose() => _fx.Dispose();

    private static JsonObject TaskOf(Hoshin.Workflows.Activities.ActivityResult r) => r.Payload!["task"]!.AsObject();

    [Fact]
    public void No_signatures_starts_at_writeTests()
    {
        _fx.CheckoutChangeBranch();
        _fx.CommitStep("T1", "work");

        var result = _starter.Start(_fx.Context("taskStart", taskIndex: 1));

        Assert.Equal("task.ready", result.Event);
        Assert.Equal("T2", TaskOf(result)["id"]!.GetValue<string>());
        Assert.False(TaskOf(result)["hasSignatures"]!.GetValue<bool>());
        Assert.False(TaskOf(result)["testsCommitted"]!.GetValue<bool>());
        Assert.Equal(2, result.Payload!["taskCount"]!.GetValue<int>());
        Assert.Equal(1, result.Payload!["taskIndex"]!.GetValue<int>());
    }

    [Fact]
    public void Signatures_start_at_scaffold()
    {
        var result = _starter.Start(_fx.Context("taskStart", taskIndex: 0));

        Assert.Equal("task.ready", result.Event);
        Assert.Equal("T1", TaskOf(result)["id"]!.GetValue<string>());
        Assert.True(TaskOf(result)["hasSignatures"]!.GetValue<bool>());
        Assert.False(TaskOf(result)["testsCommitted"]!.GetValue<bool>());
    }

    [Fact]
    public void Committed_tests_resume_at_implement()
    {
        _fx.CheckoutChangeBranch();
        _fx.CommitStep("T1", "stubs");
        _fx.CommitStep("T1", "test");
        var before = TestGitFixture.Git(_fx.Product, "rev-list", "--count", "HEAD");

        var result = _starter.Start(_fx.Context("taskStart", taskIndex: 0));

        Assert.True(TaskOf(result)["testsCommitted"]!.GetValue<bool>());
        Assert.False(TaskOf(result)["hasSignatures"]!.GetValue<bool>());
        Assert.Equal(before, TestGitFixture.Git(_fx.Product, "rev-list", "--count", "HEAD"));
    }

    [Fact]
    public void Committed_stubs_without_tests_resume_at_writeTests()
    {
        _fx.CheckoutChangeBranch();
        _fx.CommitStep("T1", "stubs");

        var result = _starter.Start(_fx.Context("taskStart", taskIndex: 0));

        Assert.False(TaskOf(result)["hasSignatures"]!.GetValue<bool>());
        Assert.False(TaskOf(result)["testsCommitted"]!.GetValue<bool>());
    }

    [Fact]
    public void Another_tasks_commits_do_not_count()
    {
        _fx.CheckoutChangeBranch();
        _fx.CommitStep("T1", "stubs");
        _fx.CommitStep("T1", "test");
        _fx.CommitStep("T1", "work");

        var result = _starter.Start(_fx.Context("taskStart", taskIndex: 1));

        Assert.Equal("T2", TaskOf(result)["id"]!.GetValue<string>());
        Assert.False(TaskOf(result)["testsCommitted"]!.GetValue<bool>());
    }

    [Fact]
    public void The_task_index_comes_from_git_not_from_the_entity()
    {
        _fx.CheckoutChangeBranch();
        _fx.CommitStep("T1", "work");

        var ahead = _starter.Start(_fx.Context("taskStart", taskIndex: 0));
        var behind = _starter.Start(_fx.Context("taskStart", taskIndex: 1));

        Assert.Equal(1, ahead.Payload!["taskIndex"]!.GetValue<int>());
        Assert.Equal("T2", TaskOf(ahead)["id"]!.GetValue<string>());
        Assert.Equal(1, behind.Payload!["taskIndex"]!.GetValue<int>());
    }

    [Fact]
    public void The_first_task_without_a_work_commit_is_the_one_to_start()
    {
        _fx.CheckoutChangeBranch();
        _fx.CommitStep("T1", "stubs");
        _fx.CommitStep("T1", "test");
        _fx.CommitStep("T2", "work");

        var result = _starter.Start(_fx.Context("taskStart", taskIndex: 1));

        Assert.Equal(0, result.Payload!["taskIndex"]!.GetValue<int>());
        Assert.Equal("T1", TaskOf(result)["id"]!.GetValue<string>());
    }

    [Fact]
    public void Every_task_done_raises_tasks_done()
    {
        _fx.CheckoutChangeBranch();
        _fx.CommitStep("T1", "work");
        _fx.CommitStep("T2", "work");

        var result = _starter.Start(_fx.Context("taskStart", taskIndex: 2));

        Assert.Equal("tasks.done", result.Event);
        Assert.Equal(2, result.Payload!["taskIndex"]!.GetValue<int>());
        Assert.Equal(2, result.Payload!["taskCount"]!.GetValue<int>());
        Assert.Equal(0, result.Payload!["attempt"]!.GetValue<int>());
    }

    [Fact]
    public void Task_start_retires_the_run_key_it_found()
    {
        // A run that timed out still holds run.key; retiring it as judged keeps a late kata.done for it out of the retried step (ruling 33a).
        var retried = _starter.Start(_fx.Context("taskStart", runHead: "0123456789abcdef0123456789abcdef01234567"));
        var first = _starter.Start(_fx.Context("taskStart"));

        Assert.Equal("greeting-scaffold-0-0-5", retried.Payload!["judgedKey"]!.GetValue<string>());
        Assert.False(first.Payload!.ContainsKey("judgedKey"));
    }

    [Fact]
    public void Task_start_always_resets_attempt()
    {
        var result = _starter.Start(_fx.Context("taskStart", attempt: 2));

        Assert.Equal(0, result.Payload!["attempt"]!.GetValue<int>());
    }

    [Fact]
    public void Max_attempts_defaults_to_three_and_keeps_a_configured_value()
    {
        var absent = _starter.Start(_fx.Context("taskStart"));
        var configured = _starter.Start(_fx.Context("taskStart", extra: new JsonObject { ["maxAttempts"] = 5 }));

        Assert.Equal(3, absent.Payload!["maxAttempts"]!.GetValue<int>());
        Assert.Equal(5, configured.Payload!["maxAttempts"]!.GetValue<int>());
    }

    [Fact]
    public void Missing_change_branch_is_created_from_base()
    {
        Assert.Null(_fx.Git.Tip(_fx.Product, TaskLoopFixture.Branch));

        _starter.Start(_fx.Context("taskStart"));

        Assert.Equal(_fx.Git.Tip(_fx.Product, "main"), _fx.Git.Tip(_fx.Product, TaskLoopFixture.Branch));
        Assert.Equal("main", _fx.Git.CurrentBranch(_fx.Product));
    }

    [Fact]
    public void Drift_at_task_start_raises_changedAfterAccept()
    {
        var ctx = _fx.Context("taskStart");
        _fx.EditPlanByHand();

        var result = _starter.Start(ctx);

        Assert.Equal("draft.changedAfterAccept", result.Event);
        Assert.Null(_fx.Git.Tip(_fx.Product, TaskLoopFixture.Branch));
    }
}
