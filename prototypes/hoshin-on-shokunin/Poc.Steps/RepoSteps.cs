using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shokunin.Modules.Entities.Domain;
using Shokunin.Statecharts.Runtime;

namespace Poc.Steps;

/// <summary>Submits commands to other entities in process, through the same idempotent intake the HTTP endpoint uses.</summary>
public sealed class InProcessCommands(IServiceScopeFactory scopes, ILogger<InProcessCommands> logger)
{
    public async Task<CommandStatus> Submit(string commandId, string entityId, string evt, JsonObject? payload)
    {
        using var scope = scopes.CreateScope();
        var submitter = scope.ServiceProvider.GetRequiredService<CommandSubmitter>();
        var result = await submitter.Submit(new SubmitCommandCommand(commandId.ToLowerInvariant(), entityId, evt, payload), CancellationToken.None);
        if (!result.IsSuccess)
            throw new InvalidOperationException($"Command {commandId} ({evt} -> {entityId}) was refused: {result.Error}");
        logger.LogInformation("Command {CommandId} {Event} -> {Entity}: {Status}", commandId, evt, entityId, result.Value!.Status);
        return result.Value!.Status;
    }

    public EntityInstance? Load(string entityId)
    {
        using var scope = scopes.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IEntityStore>().Load(entityId);
    }
}

/// <summary>The change states that hold (or are about to use) the repository.</summary>
public static class Holding
{
    public static readonly HashSet<string> States =
    [
        "awaitingRepos", "scaffold", "scaffoldRunning", "judgeScaffold", "writeTests", "writeTestsRunning", "judgeRed",
        "implement", "implementRunning", "judgeGreen",
    ];

    public static string RepoEntityId(string repoPath)
    {
        var full = Path.GetFullPath(repoPath).TrimEnd('\\', '/').ToLowerInvariant();
        var chars = full.Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray();
        return "repo-" + new string(chars).Trim('-');
    }
}

/// <summary>
/// The change's <c>awaitingRepos</c> activity: claims the repository and raises nothing. The repository entity answers with
/// <c>repos.granted</c>. A claim that lands while the repository entity is between states is dropped unhandled, so it is retried under the
/// next deterministic command id; a relaunch replays the same ids and the intake's idempotency absorbs them.
/// </summary>
public sealed class ClaimRepoStep(InProcessCommands commands, ILogger<ClaimRepoStep> logger) : PocStep(logger)
{
    protected override async Task<StepOutcome?> Run(StepContext ctx)
    {
        var repoId = ctx.Str("repoEntity");
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var status = await commands.Submit($"claim-{ctx.EntityId}-{ctx.Seq}-{attempt}", repoId, "claim",
                new JsonObject { ["claimant"] = ctx.EntityId });
            if (status == CommandStatus.Applied) return null;
            await Task.Delay(500);
        }
        throw new InvalidOperationException($"Could not claim {repoId} after 600 tries.");
    }
}

/// <summary>Releases the repository on leaving the build half. Raises <c>released</c>, or nothing when used as <c>stuck</c>'s entry activity.</summary>
public abstract class ReleaseRepoStep(InProcessCommands commands, ILogger logger) : PocStep(logger)
{
    protected abstract string? DoneEvent { get; }

    protected override async Task<StepOutcome?> Run(StepContext ctx)
    {
        var repoId = ctx.Str("repoEntity");
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var status = await commands.Submit($"release-{ctx.EntityId}-{ctx.Seq}-{attempt}", repoId, "release",
                new JsonObject { ["releaser"] = ctx.EntityId });
            if (status == CommandStatus.Applied) break;

            // Unhandled: either the repository is between states (retry), or it is free / held by someone else (nothing to release).
            var repo = commands.Load(repoId);
            var holder = repo?.Data["holder"] is JsonValue h && h.TryGetValue<string>(out var s) ? s : null;
            if (repo is null || repo.State == "free" || (repo.State == "held" && holder != ctx.EntityId)) break;
            await Task.Delay(500);
        }
        return DoneEvent is null ? null : new StepOutcome(DoneEvent);
    }
}

public sealed class ReleaseAndFinishStep(InProcessCommands c, ILogger<ReleaseAndFinishStep> l) : ReleaseRepoStep(c, l)
{
    protected override string? DoneEvent => "released";
}

public sealed class ReleaseQuietlyStep(InProcessCommands c, ILogger<ReleaseQuietlyStep> l) : ReleaseRepoStep(c, l)
{
    protected override string? DoneEvent => null;
}

/// <summary>Repository side: hand the hold to a change by telling it <c>repos.granted</c>.</summary>
public abstract class RepoStep(InProcessCommands commands, ILogger logger) : PocStep(logger)
{
    protected InProcessCommands Commands { get; } = commands;

    protected Task Grant(StepContext ctx, string change) =>
        Commands.Submit($"grant-{ctx.EntityId}-{change}-{ctx.Seq}", change, "repos.granted", new JsonObject { ["grantedRepo"] = ctx.EntityId });

    protected static List<string> Queue(StepContext ctx) =>
        ctx.Data["queue"] is JsonArray a ? a.Select(n => n!.GetValue<string>()).ToList() : [];

    protected static JsonArray ToArray(IEnumerable<string> items) => new(items.Select(i => (JsonNode)JsonValue.Create(i)!).ToArray());

    protected static string? Holder(StepContext ctx) => ctx.OptStr("holder");
}

/// <summary><c>granting</c>: the repository was free; the claimant becomes the holder.</summary>
public sealed class RepoGrantStep(InProcessCommands c, ILogger<RepoGrantStep> l) : RepoStep(c, l)
{
    protected override async Task<StepOutcome?> Run(StepContext ctx)
    {
        var claimant = ctx.Str("claimant");
        await Grant(ctx, claimant);
        return new StepOutcome("granted", new JsonObject { ["holder"] = claimant });
    }
}

/// <summary>
/// <c>queueing</c>: a claim arrived while held. The holder re-claiming (a relaunched claim) is granted again; a holder that has left the
/// holding states leaked its hold, which is dropped and handed on (the parent design's backstop); anyone else joins the queue.
/// </summary>
public sealed class RepoQueueStep(InProcessCommands c, ILogger<RepoQueueStep> l) : RepoStep(c, l)
{
    protected override async Task<StepOutcome?> Run(StepContext ctx)
    {
        var claimant = ctx.Str("claimant");
        var holder = Holder(ctx);
        var queue = Queue(ctx);

        if (claimant == holder)
        {
            await Grant(ctx, claimant);
            return new StepOutcome("queued");
        }

        if (!queue.Contains(claimant)) queue.Add(claimant);

        var holderEntity = holder is null ? null : Commands.Load(holder);
        var leaked = holderEntity is null || !Holding.States.Contains(holderEntity.State);
        if (leaked)
        {
            var next = queue[0];
            Log.LogWarning("Holder {Holder} of {Repo} is in {State}, not a holding state; handing the hold to {Next}",
                holder, ctx.EntityId, holderEntity?.State, next);
            await Grant(ctx, next);
            return new StepOutcome("queued", new JsonObject { ["holder"] = next, ["queue"] = ToArray(queue.Skip(1)), ["leakedFrom"] = holder });
        }

        return new StepOutcome("queued", new JsonObject { ["queue"] = ToArray(queue) });
    }
}

/// <summary><c>releasing</c>: a release from the holder frees the repository or hands it to the next in the queue.</summary>
public sealed class RepoReleaseStep(InProcessCommands c, ILogger<RepoReleaseStep> l) : RepoStep(c, l)
{
    protected override async Task<StepOutcome?> Run(StepContext ctx)
    {
        var releaser = ctx.Str("releaser");
        var queue = Queue(ctx).Where(q => q != releaser).ToList();
        if (releaser != Holder(ctx))
            return new StepOutcome("release.ignored", new JsonObject { ["queue"] = ToArray(queue) });
        if (queue.Count == 0)
            return new StepOutcome("freed", new JsonObject { ["holder"] = null, ["queue"] = new JsonArray() });

        var next = queue[0];
        await Grant(ctx, next);
        return new StepOutcome("handed", new JsonObject { ["holder"] = next, ["queue"] = ToArray(queue.Skip(1)) });
    }
}
