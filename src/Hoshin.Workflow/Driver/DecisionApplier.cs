using Hoshin.Workflow.Changes;
using Hoshin.Workflow.Engine;

namespace Hoshin.Workflow.Driver;

/// <summary>What a person's decision did. <paramref name="Applied"/> is false when nothing could be recorded or committed.</summary>
public sealed record DecisionOutcome(DecisionKind Kind, bool Applied, string Summary, IReadOnlyList<string> Commits)
{
    public static DecisionOutcome NotApplied(DecisionKind kind, string summary) => new(kind, false, summary, []);
}

/// <summary>
/// Applies a person's decision to the change: accept a document or the fix documents, approve, decline, reject the
/// intent, reopen an accepted document, retry a task that used up its attempts, override a task that failed an attempt, or abandon the change. It checks the change accepts the decision now (through
/// <see cref="WorkflowEngine.Gate"/>) and never decides who may make it: that is the host's job.
/// </summary>
public sealed class DecisionApplier(IApprovalRecorder approvals, IDocumentCommitter documents, TaskRestarter restarter, TaskOverrider overrider, ChangeAbandoner abandoner)
{
    private readonly IApprovalRecorder _approvals = approvals ?? throw new ArgumentNullException(nameof(approvals));
    private readonly IDocumentCommitter _documents = documents ?? throw new ArgumentNullException(nameof(documents));
    private readonly TaskRestarter _restarter = restarter ?? throw new ArgumentNullException(nameof(restarter));
    private readonly TaskOverrider _overrider = overrider ?? throw new ArgumentNullException(nameof(overrider));
    private readonly ChangeAbandoner _abandoner = abandoner ?? throw new ArgumentNullException(nameof(abandoner));

    /// <summary>The skill name whose gate decides whether <paramref name="kind"/> is allowed now.</summary>
    public static string GateSkill(DecisionKind kind) => kind switch
    {
        DecisionKind.Accept or DecisionKind.Approve => "accept",
        DecisionKind.Decline => "decline",
        DecisionKind.Reject => "reject",
        DecisionKind.Reopen => "reopen",
        DecisionKind.Retry => "retry",
        DecisionKind.Override => "override",
        DecisionKind.Abandon => "abandon",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown decision."),
    };

    /// <summary>The decisions the change accepts in <paramref name="state"/>, for a host to offer.</summary>
    public static IReadOnlyList<DecisionKind> Allowed(WorkflowState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var next = WorkflowEngine.Next(state);
        return Enum.GetValues<DecisionKind>()
            .Where(k => FitsStep(k, next) && WorkflowEngine.Gate(state, GateSkill(k)) is null)
            .ToList();
    }

    /// <summary>Why <paramref name="kind"/> is refused in <paramref name="state"/>, or null when it is allowed.</summary>
    public static string? Refusal(WorkflowState state, DecisionKind kind)
    {
        ArgumentNullException.ThrowIfNull(state);
        var next = WorkflowEngine.Next(state);
        if (!FitsStep(kind, next))
        {
            return $"`{kind.ToString().ToLowerInvariant()}` does not apply now. The next step is {WorkflowEngine.Describe(next)}.";
        }

        return WorkflowEngine.Gate(state, GateSkill(kind));
    }

    /// <summary>Accepts what is awaiting acceptance, or approves when the change awaits approval.</summary>
    public DecisionOutcome Accept(WorkflowRepo repo, WorkflowState state, string approvalNote)
    {
        ArgumentNullException.ThrowIfNull(state);
        switch (WorkflowEngine.Next(state))
        {
            case NeedsApproval:
                return Approve(repo, state, approvalNote);
            case AwaitAccept a:
                var commit = _documents.AcceptDocument(repo, state, a.Document);
                return commit is null
                    ? DecisionOutcome.NotApplied(DecisionKind.Accept, "The acceptance could not be committed.")
                    : new DecisionOutcome(DecisionKind.Accept, true, $"The {a.Document.ToWireName()} is accepted, committed as {WorkflowEngine.Short(commit)}.{(a.Document == WorkflowDocument.Plan ? RestartUnfinished(repo, state, commit) : "")}", [commit]);
            case AwaitAcceptFix:
                var commits = _documents.AcceptFixDocuments(repo, state);
                return commits.Count == 0
                    ? DecisionOutcome.NotApplied(DecisionKind.Accept, "The light-track fix acceptance could not be committed.")
                    : new DecisionOutcome(DecisionKind.Accept, true, $"The light-track fix documents are accepted ({string.Join(", ", commits.Select(WorkflowEngine.Short))}).{RestartUnfinished(repo, state, commits[^1])}", commits);
            default:
                return DecisionOutcome.NotApplied(DecisionKind.Accept, "Nothing is awaiting acceptance.");
        }
    }

    /// <summary>Records the person's approval of the built change.</summary>
    public DecisionOutcome Approve(WorkflowRepo repo, WorkflowState state, string note)
    {
        _approvals.Answer(repo, state, approved: true, note);
        return new DecisionOutcome(DecisionKind.Approve, true, "The engineer's approval is recorded.", []);
    }

    /// <summary>Records a declined approval; <paramref name="reason"/> becomes the fix the next build makes.</summary>
    public DecisionOutcome Decline(WorkflowRepo repo, WorkflowState state, string reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            return DecisionOutcome.NotApplied(DecisionKind.Decline, "Declining approval requires a reason.");
        }

        _approvals.Answer(repo, state, approved: false, reason.Trim());
        return new DecisionOutcome(DecisionKind.Decline, true, $"The engineer declined approval: {reason.Trim()}.", []);
    }

    /// <summary>Rejects the intent, which closes the change.</summary>
    public DecisionOutcome Reject(WorkflowRepo repo, WorkflowState state)
    {
        var commit = _documents.RejectIntent(repo, state);
        return commit is null
            ? DecisionOutcome.NotApplied(DecisionKind.Reject, "The rejection could not be committed.")
            : new DecisionOutcome(DecisionKind.Reject, true, $"The intent is rejected, committed as {WorkflowEngine.Short(commit)}.", [commit]);
    }

    /// <summary>Reopens <paramref name="document"/>, or the latest accepted document when it is null.</summary>
    public DecisionOutcome Reopen(WorkflowRepo repo, WorkflowState state, WorkflowDocument? document)
    {
        var target = ReopenTarget(state, document);
        if (target is null)
        {
            return DecisionOutcome.NotApplied(DecisionKind.Reopen, "Specify an accepted document to reopen (`intent`, `spec`, or `plan`).");
        }

        var name = target.Value.ToWireName();
        var commit = _documents.ReopenDocument(repo, state, target.Value);
        return commit is null
            ? DecisionOutcome.NotApplied(DecisionKind.Reopen, $"Could not reopen {name}.")
            : new DecisionOutcome(DecisionKind.Reopen, true, $"The {name} is reopened (`status: draft`), committed as {WorkflowEngine.Short(commit)}.", [commit]);
    }

    /// <summary>Restarts <paramref name="taskId"/>, which used up its attempts, with a fresh budget from its checkout's HEAD.</summary>
    public DecisionOutcome Retry(WorkflowRepo repo, WorkflowState state, string taskId)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (WorkflowEngine.Next(state) is not Stopped stopped || !string.Equals(stopped.Task, taskId?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return DecisionOutcome.NotApplied(DecisionKind.Retry, $"Only a task that used up its attempts is retried. The next step is {WorkflowEngine.Describe(WorkflowEngine.Next(state))}.");
        }

        var task = state.Plan.Tasks.First(t => t.Id == stopped.Task);
        if (_restarter.Retry(repo, task) is not { } retried)
        {
            return DecisionOutcome.NotApplied(DecisionKind.Retry, $"{task.Id} could not be restarted: the HEAD of its checkout can't be read.");
        }

        var adopted = retried.Adopted.Count == 0
            ? ""
            : $" It builds on {retried.Adopted.Count} commit(s) made since its last start: {string.Join("; ", retried.Adopted)}.";
        return new DecisionOutcome(DecisionKind.Retry, true, $"{task.Id} restarts from {WorkflowEngine.Short(retried.Restart.StartHead)} as attempt {retried.Restart.FromAttempt}, with {state.Plan.EffectiveMaxAttempts} attempts.{adopted}", []);
    }

    /// <summary>
    /// Logs <paramref name="taskId"/>, which failed an attempt (stopped, or between attempts), as done with its work as it is
    /// and <paramref name="reason"/> as the build log's departure. Checks and review still gate the change.
    /// </summary>
    public DecisionOutcome Override(WorkflowRepo repo, WorkflowState state, string taskId, string reason)
    {
        ArgumentNullException.ThrowIfNull(state);
        var next = WorkflowEngine.Next(state);
        var failed = next switch
        {
            Stopped s => s.Task,
            Retry r => r.Agent.Task,
            _ => null,
        };
        var task = state.Plan.Tasks.FirstOrDefault(t => string.Equals(t.Id, failed, StringComparison.Ordinal));
        if (task is null || !string.Equals(task.Id, taskId?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return DecisionOutcome.NotApplied(DecisionKind.Override, $"Only a task that failed an attempt is overridden. The next step is {WorkflowEngine.Describe(next)}.");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            return DecisionOutcome.NotApplied(DecisionKind.Override, $"An override needs a reason, which the build log keeps as {task.Id}'s departure.");
        }

        var outcome = _overrider.Override(repo, state, task, reason);
        if (outcome.Verdict is not { } verdict)
        {
            return DecisionOutcome.NotApplied(DecisionKind.Override, $"{task.Id} is not overridden: {outcome.Refusal}");
        }

        return new DecisionOutcome(
            DecisionKind.Override,
            true,
            $"{task.Id} is logged as overridden by the engineer at {WorkflowEngine.Short(verdict.Head)}, with {outcome.Commits.Count} commit(s) and the departure \"{reason.Trim()}\". build.finish checks and review still gate the change.",
            outcome.Commits);
    }

    /// <summary>
    /// Discards <paramref name="repo"/>'s change (D15) and says how to recover: the command that brings each deleted branch
    /// back, and the uncommitted files nothing brings back. <paramref name="sessionCwd"/> is where the asking session runs.
    /// </summary>
    public DecisionOutcome Abandon(WorkflowRepo repo, string? sessionCwd)
    {
        ArgumentNullException.ThrowIfNull(repo);
        var outcome = _abandoner.Abandon(repo, sessionCwd);
        if (outcome.Problems.Count > 0)
        {
            return DecisionOutcome.NotApplied(DecisionKind.Abandon, $"`{repo.ChangeKey}` is not abandoned: {string.Join("; ", outcome.Problems)}.");
        }

        var recovery = outcome.Recovery.Select(t => $" {t.Repo}: `git branch {t.Branch} {t.Tip}` in {t.Path} brings its branch back.");
        var discarded = outcome.Discarded.Count == 0 ? "" : $" Discarded uncommitted files, which nothing brings back: {string.Join(", ", outcome.Discarded)}.";
        var kept = outcome.Kept.Count == 0 ? "" : $" Kept: {string.Join("; ", outcome.Kept)}.";
        return new DecisionOutcome(
            DecisionKind.Abandon,
            true,
            $"`{repo.ChangeKey}` is abandoned. Removed: {string.Join(", ", outcome.Removed)}.{string.Concat(recovery)}{discarded}{kept}",
            [.. outcome.Recovery.Select(t => t.Tip)]);
    }

    /// <summary>The document a reopen applies to: the one named when it is accepted, else the latest accepted one.</summary>
    public static WorkflowDocument? ReopenTarget(WorkflowState state, WorkflowDocument? document)
    {
        ArgumentNullException.ThrowIfNull(state);
        static bool Accepted(WorkflowDocState d) => d is { InHead: true, HeadStatus: "accepted" };
        if (document is { } named)
        {
            return Accepted(state.Document(named)) ? named : null;
        }

        foreach (var candidate in new[] { WorkflowDocument.Plan, WorkflowDocument.Spec, WorkflowDocument.Intent })
        {
            if (Accepted(state.Document(candidate)))
            {
                return candidate;
            }
        }

        return null;
    }

    private static bool FitsStep(DecisionKind kind, Step next) => kind switch
    {
        DecisionKind.Accept => next is AwaitAccept or AwaitAcceptFix,
        DecisionKind.Approve or DecisionKind.Decline => next is NeedsApproval,
        DecisionKind.Reject or DecisionKind.Reopen or DecisionKind.Abandon => true,
        DecisionKind.Retry => next is Stopped,
        DecisionKind.Override => next.Kind is StepKind.Stopped or StepKind.Retry,
        _ => false,
    };

    private string RestartUnfinished(WorkflowRepo repo, WorkflowState state, string commit)
    {
        var restarted = _restarter.RestartUnfinished(repo, state, $"the plan was accepted again at {WorkflowEngine.Short(commit)}");
        return restarted.Count == 0 ? "" : $" {string.Join(", ", restarted)} restart{(restarted.Count == 1 ? "s" : "")} from it with a fresh budget.";
    }
}
