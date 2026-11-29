using Hoshin.Workflow.Common;
using Hoshin.Workflow.Driver;
using Hoshin.Workflow.Engine;

namespace Hoshin.Cli.Hooks;

/// <summary>Handles <c>hoshin hook start</c> (skill detection, human-only approval/acceptance/rejection/reopen enforcement, gate checks, and step dispatch).</summary>
internal sealed class StartHandler(
    IHookAdapter adapter,
    IHookRunResolver runResolver,
    DecisionApplier decisions,
    IChangeStarter changeStarter,
    StepAdvancer advancer,
    IFileSystem fileSystem,
    TimeProvider timeProvider)
{
    private readonly IHookAdapter _adapter = adapter ?? throw new ArgumentNullException(nameof(adapter));
    private readonly IHookRunResolver _runResolver = runResolver ?? throw new ArgumentNullException(nameof(runResolver));
    private readonly DecisionApplier _decisions = decisions ?? throw new ArgumentNullException(nameof(decisions));
    private readonly StartChangeResolver _changes = new(changeStarter, runResolver, fileSystem, timeProvider);
    private readonly StepAdvancer _advancer = advancer ?? throw new ArgumentNullException(nameof(advancer));
    private readonly IFileSystem _fs = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
    private readonly TimeProvider _time = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

    public (string? Output, string Decision) Handle(NormalizedHookEvent ev, string? rolesRoot)
    {
        var resolved = _runResolver.Resolve(ev);
        if (resolved is null)
        {
            return (_adapter.EmptyOutput(ev.Harness), "no repo");
        }

        var repo = resolved.WorkflowRepo;

        var invocation = SkillInvocationDetector.Detect(ev);
        if (invocation is { Skill: "setup" or "context" })
        {
            // H2: setup/context never take over the run, never touch run.json/step.json/stop-blocks, and work without a change plan.
            return (_adapter.EmptyOutput(ev.Harness), $"{invocation.Skill}: allowed");
        }

        if (TryGetOtherActiveRunOwner(repo, ev, out var ownerMarker, out var ownerStep))
        {
            return invocation is null
                ? (_adapter.EmptyOutput(ev.Harness), "different session owns active run")
                : EmitStartContext(ev, repo, FormatOtherSessionOwnsRun(ownerMarker!, ownerStep!), $"blocked: session {ownerMarker!.SessionId} owns active {ownerStep!.Kind}");
        }

        if (TryDrainAntigravityPendingContext(ev, repo) is { } drained)
        {
            return drained;
        }

        return invocation is null
            ? (_adapter.EmptyOutput(ev.Harness), "not ours")
            : HandleSkillInvocation(ev, repo, resolved.ProductRepoName, invocation, rolesRoot);
    }

    private bool TryGetOtherActiveRunOwner(WorkflowRepo repo, NormalizedHookEvent ev, out RunMarker? marker, out CurrentStep? step)
    {
        marker = null;
        step = null;
        if (!_fs.FileExists(repo.RunMarkerPath))
        {
            return false;
        }

        marker = repo.ReadRunMarker();
        step = repo.ReadStep();
        return step is not null
            && WorkflowEngine.HasOwner(step.Kind)
            && HookSessionScope.IsActiveNonStale(marker, step, _time.GetUtcNow())
            && !HookSessionScope.IsParentRunSession(marker!, ev);
    }

    private static string FormatOtherSessionOwnsRun(RunMarker marker, CurrentStep step)
    {
        var owner = string.IsNullOrWhiteSpace(marker.SessionId) ? "another session" : $"session `{marker.SessionId}`";
        var stepDesc = string.IsNullOrWhiteSpace(step.Task) ? step.Kind.ToString() : $"{step.Kind} ({step.Task})";
        return $"Another session ({owner}) currently owns the active `{stepDesc}` run for this change. Wait for that session to finish before running a workflow command here. Tell the engineer, then end your turn.";
    }

    private (string? Output, string Decision)? TryDrainAntigravityPendingContext(NormalizedHookEvent ev, WorkflowRepo repo)
    {
        if (!ev.IsAntigravity || ev.EventName != "PreInvocation")
        {
            return null;
        }

        var pending = TurnState.TryDrainPendingContext(repo, _fs);
        return pending is null ? null : (_adapter.ContextOutput(ev, pending), "injected pending context");
    }

    private (string? Output, string Decision) HandleSkillInvocation(
        NormalizedHookEvent ev,
        WorkflowRepo repo,
        string? sessionRepo,
        SkillInvocation invocation,
        string? rolesRoot)
    {
        var invoked = invocation.Skill;
        var rawArgs = (ev.CommandArgs ?? invocation.Args ?? "").Trim();
        var isFixAccept = IsFixAcceptCommand(invoked, rawArgs);

        if (RequiresHumanInvocation(invoked, isFixAccept) && invocation.Source != SkillInvocationSource.User)
        {
            var cmd = FormatHumanOnlyCommand(invoked, isFixAccept, ev.Harness);
            return EmitStartContext(ev, repo, $"Only the engineer can approve, decline, accept, reopen, retry, override, abandon, or reject a change. Ask the engineer to type `{cmd}`, then end your turn.", $"{invoked}: refused model-sourced invocation");
        }

        if (ev.IsAntigravity && ev.EventName == "PreInvocation")
        {
            var turnKey = $"{ev.SessionId}|{invoked}|{ev.LastUserInput?.Trim()}";
            if (TurnState.IsDuplicateAntigravityStart(repo, turnKey, _fs))
            {
                return (_adapter.EmptyOutput(ev.Harness), $"already started {invoked} in this turn");
            }
        }

        if (_changes.TryResolveOrStart(ev, ref repo, invocation, isFixAccept, EmitStartContext, out var earlyResponse))
        {
            return earlyResponse;
        }

        if (invoked == "abandon")
        {
            var abandoned = _decisions.Abandon(repo, ev.Cwd);
            return EmitStartContext(ev, repo, $"{abandoned.Summary} Tell the engineer, then end your turn.", abandoned.Applied ? "abandon: discarded" : "abandon: refused");
        }

        var buildInstructions = ExtractBuildInstructions(invoked, rawArgs);
        var state = _advancer.ReadState(repo, rolesRoot, out var error, sessionRepo, buildInstructions);
        if (state is null)
        {
            return EmitStartContext(ev, repo, error ?? "There is no change plan in this repository. Tell the engineer, then end your turn.", "no plan");
        }

        var gate = EvaluateGate(state, invoked, rawArgs, isFixAccept, ev.Harness, out var gateDecision);
        if (gate is not null)
        {
            return EmitStartContext(ev, repo, gate, gateDecision!);
        }

        StartRun(repo, ev);
        return DispatchSkill(ev, repo, state, sessionRepo, invocation, isFixAccept, rolesRoot, buildInstructions);
    }

    private static string? EvaluateGate(
        WorkflowState state, string invoked, string rawArgs, bool isFixAccept, HookHarness harness, out string? decision)
    {
        var gate = isFixAccept ? WorkflowEngine.GateFixAccept(state) : WorkflowEngine.Gate(state, invoked);
        if (gate is not null)
        {
            decision = $"{invoked}: refused, next is {WorkflowEngine.Next(state).Kind}";
            return gate + " Tell the person who asked, in one or two sentences, then end your turn.";
        }

        if (invoked == "decline" && rawArgs.Length == 0)
        {
            decision = "decline: missing reason";
            return $"Declining approval requires a reason. Ask the engineer to type `{HookInstructions.SkillCommand("decline", harness)} <reason>`, then end your turn.";
        }

        decision = null;
        return null;
    }

    private static bool RequiresHumanInvocation(string invoked, bool isFixAccept) =>
        invoked is "accept" or "decline" or "done" or "reject" or "reopen" or "retry" or "override" or "abandon" || isFixAccept;

    private static string FormatHumanOnlyCommand(string invoked, bool isFixAccept, HookHarness harness) => invoked switch
    {
        _ when isFixAccept => $"{HookInstructions.SkillCommand("fix", harness)} --accept",
        "decline" => $"{HookInstructions.SkillCommand("decline", harness)} <reason>",
        "retry" => $"{HookInstructions.SkillCommand("retry", harness)} <task>",
        "override" => $"{HookInstructions.SkillCommand("override", harness)} <task> <reason>",
        "reject" or "reopen" or "abandon" => HookInstructions.SkillCommand(invoked, harness),
        _ => HookInstructions.SkillCommand("accept", harness),
    };

    private static string? ExtractBuildInstructions(string invoked, string rawArgs) =>
        invoked == "build" && rawArgs.Length > 0 ? rawArgs : null;

    private static bool IsFixAcceptCommand(string invoked, string rawArgs) =>
        invoked == "fix" && rawArgs.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Any(t => string.Equals(t, "--accept", StringComparison.OrdinalIgnoreCase));

    private void StartRun(WorkflowRepo repo, NormalizedHookEvent ev)
    {
        _fs.CreateDirectory(repo.HoshinDir);
        repo.WriteRunMarker(new RunMarker(_time.GetUtcNow(), ev.SessionId, ev.HarnessName, repo.ChangeFolder, repo.ChangeKey));
        StopCounterStore.ResetAll(repo);
    }

    private (string? Output, string Decision) DispatchSkill(
        NormalizedHookEvent ev, WorkflowRepo repo, WorkflowState state, string? sessionRepo,
        SkillInvocation invocation, bool isFixAccept, string? rolesRoot, string? buildInstructions)
    {
        var invoked = invocation.Skill;
        var args = (ev.CommandArgs ?? invocation.Args ?? "").Trim();

        if (invoked == "decline")
        {
            _decisions.Decline(repo, state, args);
            ClearRunIfOwned(repo, ev);
            return EmitStartContext(ev, repo, $"The engineer declined approval: {args}. Tell the engineer the next step is building the fix (`{HookInstructions.SkillCommand("build", ev.Harness)}`). Then end your turn.", "decline: recorded");
        }

        if (invoked == "reject")
        {
            return HandleReject(ev, repo, state, rolesRoot);
        }

        if (invoked == "reopen")
        {
            return HandleReopen(ev, repo, state, args, rolesRoot);
        }

        if (invoked is "retry" or "override")
        {
            return HandleTaskDecision(ev, repo, state, invoked, args, rolesRoot);
        }

        var disagreement = TurnState.FormatNewProgressDisagreement(repo, state, _fs);
        var prefix = disagreement + ApplyHumanAcceptanceIfNeeded(ev, repo, state, invoked, isFixAccept);
        if ((invoked == "accept" || isFixAccept) && TryFormatPostAcceptMessage(ev, repo, rolesRoot, prefix) is { } postAccept)
        {
            return postAccept;
        }

        var step = _advancer.Advance(repo, rolesRoot, ev.SessionId, isFixAccept ? null : invoked, sessionRepo, buildInstructions);
        ClearRunIfOwnedOrDone(repo, ev, step);

        var suffix = BuildPromptSuffix(invoked, args, step);
        return EmitStartContext(ev, repo, HookInstructions.For(step, ev.Harness, repo.ReadStep()?.DispatchNonce, prefix: prefix, suffix: suffix), $"{invoked}: {step.Kind}");
    }

    private (string? Output, string Decision) HandleReject(NormalizedHookEvent ev, WorkflowRepo repo, WorkflowState state, string? rolesRoot)
    {
        var rejected = _decisions.Reject(repo, state);
        if (!rejected.Applied)
        {
            return EmitStartContext(ev, repo, "The rejection could not be committed. Tell the engineer, then end your turn.", "reject: commit failed");
        }

        var commit = rejected.Commits[0];

        var step = _advancer.Advance(repo, rolesRoot, ev.SessionId);
        ClearRunIfOwnedOrDone(repo, ev, step);

        return EmitStartContext(ev, repo, $"The intent is rejected, committed as {WorkflowEngine.Short(commit)}. Tell the engineer the change is closed, then end your turn.", $"reject: committed {WorkflowEngine.Short(commit)}");
    }

    private (string? Output, string Decision) HandleReopen(NormalizedHookEvent ev, WorkflowRepo repo, WorkflowState state, string args, string? rolesRoot)
    {
        var target = DecisionApplier.ReopenTarget(state, ParseReopenDocument(args));
        if (target is null)
        {
            return EmitStartContext(ev, repo, "Specify an accepted document to reopen (`intent`, `spec`, or `plan`), then end your turn.", "reopen: no accepted target");
        }

        var reopened = _decisions.Reopen(repo, state, target);
        if (!reopened.Applied)
        {
            return EmitStartContext(ev, repo, $"Could not reopen {target.Value.ToWireName()}. Tell the engineer, then end your turn.", "reopen: commit failed");
        }

        var commit = reopened.Commits[0];

        var step = _advancer.Advance(repo, rolesRoot, ev.SessionId);
        return EmitStartContext(ev, repo, $"The {target.Value.ToWireName()} is reopened (`status: draft`), committed as {WorkflowEngine.Short(commit)}. Next step: {WorkflowEngine.Describe(step)}. Tell the engineer, then end your turn.", $"reopen: {target.Value.ToWireName()} {WorkflowEngine.Short(commit)}");
    }

    /// <summary>`retry &lt;task&gt;` or `override &lt;task&gt; &lt;reason&gt;`: the engineer's decision on a task that failed an attempt.</summary>
    private (string? Output, string Decision) HandleTaskDecision(NormalizedHookEvent ev, WorkflowRepo repo, WorkflowState state, string invoked, string args, string? rolesRoot)
    {
        var words = StartChangeResolver.StripLeadingFlags(args).Split([' ', '\t', '\r', '\n'], 2, StringSplitOptions.RemoveEmptyEntries);
        var taskId = words.FirstOrDefault() ?? "";
        var outcome = invoked == "retry"
            ? _decisions.Retry(repo, state, taskId)
            : _decisions.Override(repo, state, taskId, words.Length > 1 ? words[1].Trim().Trim('"').Trim() : "");
        if (!outcome.Applied)
        {
            ClearRunIfOwned(repo, ev);
            return EmitStartContext(ev, repo, $"{outcome.Summary} Tell the engineer, then end your turn.", $"{invoked}: refused");
        }

        var step = _advancer.Advance(repo, rolesRoot, ev.SessionId);
        ClearRunIfOwnedOrDone(repo, ev, step);
        return EmitStartContext(ev, repo, HookInstructions.For(step, ev.Harness, repo.ReadStep()?.DispatchNonce, prefix: outcome.Summary + "\n\n"), $"{invoked}: {step.Kind}");
    }

    private static WorkflowDocument? ParseReopenDocument(string args) =>
        StartChangeResolver.StripLeadingFlags(args).Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToLowerInvariant() switch
        {
            "intent" or "intent.md" => WorkflowDocument.Intent,
            "spec" or "spec.md" => WorkflowDocument.Spec,
            "plan" or "plan.md" => WorkflowDocument.Plan,
            _ => null,
        };

    private static string BuildPromptSuffix(string invoked, string args, Step step) => args.Length == 0
        ? ""
        : invoked == "intent"
            ? $"\n\nThe product owner's idea, as they typed it: {args}"
            : invoked == "fix" && step is WriteFix
                ? $"\n\nThe engineer's fix request: {args}"
                : "";

    private string ApplyHumanAcceptanceIfNeeded(NormalizedHookEvent ev, WorkflowRepo repo, WorkflowState state, string invoked, bool isFixAccept)
    {
        if (invoked is not ("accept" or "done") && !isFixAccept)
        {
            return "";
        }

        var next = WorkflowEngine.Next(state);
        if ((next is AwaitAccept && invoked != "accept") || (next is AwaitAcceptFix && invoked != "accept" && !isFixAccept))
        {
            return "";
        }

        if (next is not (NeedsApproval or AwaitAccept or AwaitAcceptFix))
        {
            return "";
        }

        var outcome = _decisions.Accept(repo, state, $"approved by the engineer in {(ev.IsAntigravity ? "Antigravity" : "Claude Code")}");
        return outcome.Summary + "\n\n";
    }

    private (string? Output, string Decision)? TryFormatPostAcceptMessage(
        NormalizedHookEvent ev,
        WorkflowRepo repo,
        string? rolesRoot,
        string prefix)
    {
        var updatedState = _advancer.ReadState(repo, rolesRoot, out _);
        if (updatedState is null)
        {
            return null;
        }

        var nextStep = WorkflowEngine.Next(updatedState);
        if (nextStep is WriteDocument nextWrite)
        {
            ClearRunIfOwned(repo, ev);
            return EmitStartContext(ev, repo, prefix + $"Tell the person the next step is {WorkflowEngine.Describe(nextStep)}. Then end your turn.", $"accept: next {nextStep.Kind} {nextWrite.Document.ToWireName()}");
        }

        if (nextStep is Implement)
        {
            ClearRunIfOwned(repo, ev);
            return EmitStartContext(ev, repo, prefix + $"Tell the person the plan is accepted and the next step is {WorkflowEngine.Describe(nextStep)}. Then end your turn.", "accept: next Implement");
        }

        return null;
    }

    private void ClearRunIfOwnedOrDone(WorkflowRepo repo, NormalizedHookEvent ev, Step step)
    {
        if (step is Done or Stopped)
        {
            TurnState.ClearTurnFiles(repo, _fs);
            TurnState.TryDelete(repo.RunMarkerPath, _fs);
        }
        else if (step is Handoff)
        {
            ClearRunIfOwned(repo, ev);
        }
    }

    private void ClearRunIfOwned(WorkflowRepo repo, NormalizedHookEvent ev)
    {
        if (_fs.FileExists(repo.RunMarkerPath)
            && repo.ReadRunMarker() is { } marker
            && HookSessionScope.IsParentRunSession(marker, ev))
        {
            TurnState.ClearTurnFiles(repo, _fs);
            TurnState.TryDelete(repo.RunMarkerPath, _fs);
        }
    }

    private (string? Output, string Decision) EmitStartContext(NormalizedHookEvent ev, WorkflowRepo repo, string text, string decision)
    {
        if (ev.IsAntigravity && ev.EventName == "PostToolUse")
        {
            TurnState.QueuePendingContext(repo, text, _fs);
            return (_adapter.EmptyOutput(ev.Harness), decision + " (queued for PreInvocation)");
        }

        return (_adapter.ContextOutput(ev, text), decision);
    }
}
