using Hoshin.Workflow.Documents;

namespace Hoshin.Workflow.Engine;

/// <summary>
/// Verdict policy for <c>test-only</c> tasks (D5's second kind, such as fixing a test's synchronization): no production
/// file may change, Green in the working tree, one <c>test</c> commit, and Green at that commit. Red cannot be observed
/// for a change that only touches tests, so it is recorded as not observed.
/// </summary>
public sealed class TestOnlyPolicy : ITaskVerdictPolicy
{
    public const string RedSummary = "not observed: the task changes only tests";

    public bool AppliesTo(WorkflowTask task) => task.Kind == PlanTaskKind.TestOnly;

    public WorkflowVerdict EvaluateAndCommit(TaskEvaluationContext context)
    {
        var plan = context.State.Plan;
        var task = context.Task;
        var testCmd = task.Test ?? throw new InvalidOperationException($"test-only task {task.Id} has no test command; the plan grammar requires one");
        var taskTestFiles = WorkflowRepo.ExtractTestFilesFromArgv(testCmd, context.Repo.Root, plan.EffectiveTestPatterns);
        var testChanges = context.Changed.Where(c => WorkflowRepo.IsTestPath(c.Path, plan.EffectiveTestPatterns, taskTestFiles)).ToList();
        var prodChanges = context.Changed.Where(c => !WorkflowRepo.IsTestPath(c.Path, plan.EffectiveTestPatterns, taskTestFiles)).ToList();
        if (prodChanges.Count > 0)
        {
            return RedGreenPolicy.Failed(context, RedSummary, [$"order: {task.Id} changes only tests, but production files changed: {string.Join(", ", prodChanges.Select(c => c.Path))}"]);
        }

        if (testChanges.Count == 0)
        {
            return RedGreenPolicy.Failed(context, RedSummary, [$"order: no test file was added or modified for {task.Id}"]);
        }

        var taskEnv = AllowListedCommandRunner.CollectAdditionalEnvironment(plan.EnvAllow);
        var taskTimeout = plan.EffectiveTaskTimeout(task);
        if (RedGreenPolicy.VerifyWorkingTreeGreen(context, testCmd, taskEnv, taskTimeout) is { } greenFail)
        {
            return greenFail;
        }

        var trailers = $"Plan-Task: {task.Id}\nGenerated-By: hoshin";
        var commit = context.GitCommitter.CommitPaths(context.Repo.Root, testChanges.Select(c => c.Path).ToArray(), [$"test({plan.Scope}): {task.Title}", trailers]);
        if (!commit.Ok || string.IsNullOrEmpty(commit.Sha))
        {
            return RedGreenPolicy.ResetAndFail(context, RedSummary, $"git: test commit failed: {TaskCommitHelpers.Squash(commit.Error ?? commit.Output)}");
        }

        var greenHead = context.Runner.Run(context.Repo.Root, testCmd, taskTimeout, taskEnv);
        if (!greenHead.Ok)
        {
            var kind = greenHead.TimedOut ? $"timed out after {(int)taskTimeout.TotalSeconds}s" : "failed";
            return RedGreenPolicy.ResetAndFail(context, RedSummary, $"green: `{string.Join(' ', testCmd)}` {kind} at HEAD: {TaskCommitHelpers.Squash(greenHead.Tail(15))}");
        }

        return new WorkflowVerdict(task.Id, context.Attempt, commit.Sha, true, RedSummary, [], context.At);
    }
}
