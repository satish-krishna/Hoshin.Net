using System.Text.Json.Nodes;
using Hoshin.Workflows.Activities;
using Shokunin.Modules.Entities.Domain;

namespace Hoshin.Workflows.Steps;

/// <summary>
/// The decisions of the repository lock, free of the host. A change claims on entry to <c>awaitingRepos</c> and releases on entry to
/// <c>done</c>, <c>stopped</c> and <c>draftDecision</c>; the <c>hoshin-repo</c> entity grants, queues and releases in its working states.
/// Every command carries one lowercase id and is never retried: a receiver in a working state holds it, and a relaunch replays the same id.
/// </summary>
public sealed class RepoLock(EntityCommands commands)
{
    /// <summary>The entity type of a product repository.</summary>
    public const string RepoType = "hoshin-repo";

    /// <summary>The id of the repository entity for <paramref name="repoPath"/>: <c>repo-</c> and the lowercased full path, every non-alphanumeric character as <c>-</c>.</summary>
    public static string EntityId(string repoPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repoPath);
        var full = Path.GetFullPath(repoPath).TrimEnd('\\', '/').ToLowerInvariant();
        return "repo-" + new string([.. full.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-')]).Trim('-');
    }

    /// <summary>
    /// The change side of a claim. Makes sure the repository entity exists (the first claim creates it), then submits <c>claim</c> and settles:
    /// the repository answers with <c>repos.granted</c> when the change is its holder.
    /// </summary>
    public async Task<ActivityResult> ClaimHold(ActivityContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var repoEntity = ctx.Str("repoEntity");
        await commands.Ensure(repoEntity, RepoType, new JsonObject { ["path"] = ctx.Str("repo") });
        var status = await commands.Submit($"claim-{repoEntity}-{ctx.EntityId}-{ctx.Seq}", repoEntity, "claim", new JsonObject { ["claimant"] = ctx.EntityId });
        return status == CommandStatus.DroppedUnhandled
            ? throw new InvalidOperationException($"{repoEntity} takes no claim in its current state; the change would wait for a grant that cannot come.")
            : ActivityResult.Settle();
    }

    /// <summary>
    /// The change side of a release. Never throws for a normal no-op: a change that names no repository, or whose repository entity does not exist,
    /// has nothing to release, and a release the repository drops as unhandled (it is free) is done. Whether the change holds anything is the repository's call.
    /// </summary>
    public async Task<ActivityResult> ReleaseHold(ActivityContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (ctx.OptStr("repoEntity") is not { Length: > 0 } repoEntity || commands.StateOf(repoEntity) is null)
        {
            return ActivityResult.Settle();
        }

        await commands.Submit($"release-{repoEntity}-{ctx.EntityId}-{ctx.Seq}", repoEntity, "release", new JsonObject { ["releaser"] = ctx.EntityId });
        return ActivityResult.Settle();
    }

    /// <summary><c>granting</c>: the holder when the hand-off set one, else the claimant, becomes the holder and is told <c>repos.granted</c>.</summary>
    public async Task<ActivityResult> Grant(ActivityContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var holder = ctx.OptStr("holder");
        var target = string.IsNullOrEmpty(holder) ? ctx.Str("claimant") : holder;
        await Tell(ctx, target);
        return ActivityResult.Raise("granted", new JsonObject { ["holder"] = target });
    }

    /// <summary>
    /// <c>queueing</c>: a claim arrived while the repository was held. The holder claiming again is granted again and not queued. A holder that has left
    /// the holding states leaked its hold, which is dropped; the first waiting change, in arrival order, is granted. Anyone else joins the queue once.
    /// All three raise <c>queued</c>, the only outcome of <c>queueing</c> that leads to <c>held</c>, so the chart needs no extra transition.
    /// </summary>
    public async Task<ActivityResult> Queue(ActivityContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var claimant = ctx.Str("claimant");
        var holder = ctx.OptStr("holder");
        var queue = QueueOf(ctx);

        if (claimant == holder)
        {
            await Tell(ctx, claimant);
            return ActivityResult.Raise("queued");
        }

        if (!queue.Contains(claimant))
        {
            queue.Add(claimant);
        }

        if (!string.IsNullOrEmpty(holder) && !IsHolding(holder))
        {
            var next = queue[0];
            queue.RemoveAt(0);
            await Tell(ctx, next);
            return ActivityResult.Raise("queued", new JsonObject { ["holder"] = next, ["queue"] = ToArray(queue) });
        }

        return ActivityResult.Raise("queued", new JsonObject { ["queue"] = ToArray(queue) });
    }

    /// <summary>
    /// <c>releasing</c>: frees the repository or hands it to the first waiting change (<c>granting</c> then tells that change). A release from a change that
    /// is not the holder, or that is in a holding state again (a late release), is <c>release.ignored</c>; a releaser that is queued and not holding also leaves the queue.
    /// </summary>
    public ActivityResult Release(ActivityContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var releaser = ctx.Str("releaser");
        var holder = ctx.OptStr("holder");
        var queue = QueueOf(ctx);
        var holding = IsHolding(releaser);

        if (releaser != holder || holding)
        {
            return !holding && queue.Remove(releaser)
                ? ActivityResult.Raise("release.ignored", new JsonObject { ["queue"] = ToArray(queue) })
                : ActivityResult.Raise("release.ignored");
        }

        queue.RemoveAll(q => q == releaser);
        if (queue.Count == 0)
        {
            return ActivityResult.Raise("freed", new JsonObject { ["holder"] = null, ["queue"] = new JsonArray() });
        }

        var next = queue[0];
        queue.RemoveAt(0);
        return ActivityResult.Raise("handed", new JsonObject { ["holder"] = next, ["queue"] = ToArray(queue) });
    }

    private bool IsHolding(string change) => commands.StateOf(change) is { } state && HoldingStates.Light.Contains(state);

    private Task<CommandStatus> Tell(ActivityContext ctx, string change) =>
        commands.Submit($"grant-{ctx.EntityId}-{change}-{ctx.Seq}", change, "repos.granted", null);

    private static List<string> QueueOf(ActivityContext ctx) =>
        ctx.Data["queue"] is JsonArray a ? [.. a.Select(n => n!.GetValue<string>())] : [];

    private static JsonArray ToArray(IEnumerable<string> items) => new([.. items.Select(i => (JsonNode)JsonValue.Create(i)!)]);
}
