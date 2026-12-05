using System.Text.Json.Nodes;
using Hoshin.Workflows.Activities;
using Shokunin.Modules.Entities.Domain;

namespace Hoshin.Workflows.Steps;

/// <summary>
/// The decisions of the repository lock, free of the host. A change claims on entry to <c>awaitingRepos</c> and releases on entry to
/// <c>done</c>, <c>stopped</c> and <c>draftDecision</c>; the <c>hoshin-repo</c> entity grants, queues and releases in its working states.
/// Every command carries one lowercase id and is never retried: a receiver in a working state holds it, and a relaunch replays the same id.
/// </summary>
/// <remarks>
/// A grant token ties each grant to one claim. The claim carries <c>claimSeq</c>, the change's launch seq of <c>claim-repos</c>; the repository keeps it in
/// <c>claims</c> (an array of <c>{ change, seq }</c> covering the holder and every queued change) and every <c>repos.granted</c> carries it back as
/// <c>grantFor</c>. The change takes the grant only when <c>grantFor == claimSeq</c>, so a grant held for an earlier entry of <c>awaitingRepos</c> that is
/// replayed into a later one is dropped.
/// </remarks>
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
    /// The change side of a claim. The host owns the lock's identity: it derives the repository entity id from <c>repo</c> with <see cref="EntityId"/> and writes it
    /// to the change as <c>repoEntity</c>, which the release reads. A client that sends a <c>repoEntity</c> that differs from the derived id is refused, because two ids
    /// for one checkout would let two changes build in it. The activity makes sure the repository entity exists (the first claim creates it), then submits <c>claim</c>
    /// with this launch's seq as <c>claimSeq</c> and settles with the same value written to the change: the repository answers with <c>repos.granted</c>, which the
    /// change takes only once <c>claimSeq</c> is written, so an early grant is held, not lost.
    /// </summary>
    public async Task<ActivityResult> ClaimHold(ActivityContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var repoPath = ctx.Str("repo");
        var repoEntity = EntityId(repoPath);
        if (ctx.OptStr("repoEntity") is { Length: > 0 } sent && !string.Equals(sent, repoEntity, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"The change sent repoEntity '{sent}', but the repository lock id for {repoPath} is '{repoEntity}'; send repo only, and the host derives the id.");
        }

        await commands.Ensure(repoEntity, RepoType, new JsonObject { ["path"] = repoPath });
        var payload = new JsonObject { ["claimant"] = ctx.EntityId, ["claimSeq"] = ctx.Seq };
        var status = await commands.Submit($"claim-{repoEntity}-{ctx.EntityId}-{ctx.Seq}", repoEntity, "claim", payload);
        return status == CommandStatus.DroppedUnhandled
            ? throw new InvalidOperationException($"{repoEntity} takes no claim in its current state; the change would wait for a grant that cannot come.")
            : ActivityResult.Settle(new JsonObject { ["claimSeq"] = ctx.Seq, ["repoEntity"] = repoEntity });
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

    /// <summary><c>granting</c>: the holder when the hand-off set one, else the claimant, becomes the holder and is told <c>repos.granted</c> for its claim.</summary>
    public async Task<ActivityResult> Grant(ActivityContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var claims = ClaimsOf(ctx);
        var holder = ctx.OptStr("holder");
        string target;
        if (string.IsNullOrEmpty(holder))
        {
            target = ctx.Str("claimant");
            Remember(claims, target, ctx);
        }
        else
        {
            target = holder;
        }

        await Tell(ctx, target, claims);
        return ActivityResult.Raise("granted", new JsonObject { ["holder"] = target, ["claims"] = ToClaims(claims) });
    }

    /// <summary>
    /// <c>queueing</c>: a claim arrived while the repository was held. A claimant that is not in a holding state is a stale claim and is ignored.
    /// The holder claiming again is granted again for its new claim and not queued. A holder that has left the holding states leaked its hold, which is
    /// dropped; the first waiting change that still holds a place, in arrival order, is granted. Anyone else joins the queue once.
    /// All of these raise <c>queued</c>, the only outcome of <c>queueing</c> that leads to <c>held</c>, so the chart needs no extra transition.
    /// </summary>
    public async Task<ActivityResult> Queue(ActivityContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var claimant = ctx.Str("claimant");
        if (!IsHolding(claimant))
        {
            return ActivityResult.Raise("queued");
        }

        var claims = ClaimsOf(ctx);
        Remember(claims, claimant, ctx);
        var holder = ctx.OptStr("holder");
        var queue = QueueOf(ctx);

        if (claimant == holder)
        {
            await Tell(ctx, claimant, claims);
            return ActivityResult.Raise("queued", new JsonObject { ["claims"] = ToClaims(claims) });
        }

        if (!queue.Contains(claimant))
        {
            queue.Add(claimant);
        }

        if (!string.IsNullOrEmpty(holder) && !IsHolding(holder))
        {
            queue = [.. queue.Where(IsHolding)];
            var next = queue[0];
            queue.RemoveAt(0);
            Prune(claims, next, queue);
            await Tell(ctx, next, claims);
            return ActivityResult.Raise("queued", new JsonObject { ["holder"] = next, ["queue"] = ToArray(queue), ["claims"] = ToClaims(claims) });
        }

        return ActivityResult.Raise("queued", new JsonObject { ["queue"] = ToArray(queue), ["claims"] = ToClaims(claims) });
    }

    /// <summary>
    /// <c>releasing</c>: frees the repository or hands it to the first waiting change that still holds a place (<c>granting</c> then tells that change).
    /// A release from a change that is not the holder, or that is in a holding state again (a late release), is <c>release.ignored</c>; a releaser that is
    /// queued and not holding also leaves the queue. Queued changes that are no longer in a holding state are dropped before the next one is chosen.
    /// </summary>
    public ActivityResult Release(ActivityContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var releaser = ctx.Str("releaser");
        var holder = ctx.OptStr("holder");
        var queue = QueueOf(ctx);
        var claims = ClaimsOf(ctx);
        var holding = IsHolding(releaser);

        if (releaser != holder || holding)
        {
            if (holding || !queue.Remove(releaser))
            {
                return ActivityResult.Raise("release.ignored");
            }

            claims.Remove(releaser);
            return ActivityResult.Raise("release.ignored", new JsonObject { ["queue"] = ToArray(queue), ["claims"] = ToClaims(claims) });
        }

        queue = [.. queue.Where(q => q != releaser && IsHolding(q))];
        if (queue.Count == 0)
        {
            return ActivityResult.Raise("freed", new JsonObject { ["holder"] = null, ["queue"] = new JsonArray(), ["claims"] = new JsonArray() });
        }

        var next = queue[0];
        queue.RemoveAt(0);
        Prune(claims, next, queue);
        return ActivityResult.Raise("handed", new JsonObject { ["holder"] = next, ["queue"] = ToArray(queue), ["claims"] = ToClaims(claims) });
    }

    private bool IsHolding(string change) => commands.StateOf(change) is { } state && HoldingStates.Light.Contains(state);

    /// <summary>Tells <paramref name="change"/> <c>repos.granted</c> with <c>grantFor</c> set to the claim seq the repository holds for it.</summary>
    private Task<CommandStatus> Tell(ActivityContext ctx, string change, Dictionary<string, long> claims) =>
        commands.Submit(
            $"grant-{ctx.EntityId}-{change}-{ctx.Seq}",
            change,
            "repos.granted",
            new JsonObject { ["grantFor"] = claims.TryGetValue(change, out var seq) ? seq : null });

    private static void Remember(Dictionary<string, long> claims, string change, ActivityContext ctx)
    {
        if (ctx.Data["claimSeq"] is JsonValue v && v.TryGetValue<long>(out var seq))
        {
            claims[change] = seq;
        }
    }

    /// <summary>Keeps the claim of the new holder and of each queued change; every other entry belongs to a change that left.</summary>
    private static void Prune(Dictionary<string, long> claims, string holder, List<string> queue)
    {
        foreach (var change in claims.Keys.Where(c => c != holder && !queue.Contains(c)).ToList())
        {
            claims.Remove(change);
        }
    }

    private static Dictionary<string, long> ClaimsOf(ActivityContext ctx)
    {
        var claims = new Dictionary<string, long>(StringComparer.Ordinal);
        if (ctx.Data["claims"] is JsonArray a)
        {
            foreach (var item in a.OfType<JsonObject>())
            {
                if (item["change"] is JsonValue c && c.TryGetValue<string>(out var change) && item["seq"] is JsonValue s && s.TryGetValue<long>(out var seq))
                {
                    claims[change] = seq;
                }
            }
        }

        return claims;
    }

    private static JsonArray ToClaims(Dictionary<string, long> claims) =>
        new([.. claims.Select(c => (JsonNode)new JsonObject { ["change"] = c.Key, ["seq"] = c.Value })]);

    private static List<string> QueueOf(ActivityContext ctx) =>
        ctx.Data["queue"] is JsonArray a ? [.. a.Select(n => n!.GetValue<string>())] : [];

    private static JsonArray ToArray(IEnumerable<string> items) => new([.. items.Select(i => (JsonNode)JsonValue.Create(i)!)]);
}
