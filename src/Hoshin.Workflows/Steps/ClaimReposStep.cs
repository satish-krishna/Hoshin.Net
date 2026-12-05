using Hoshin.Workflows.Activities;
using Microsoft.Extensions.Logging;
using Shokunin.Statecharts.Runtime;

namespace Hoshin.Workflows.Steps;

/// <summary>The entry activity (<c>claim-repos</c>) of <c>awaitingRepos</c>: claims the product repository and settles. The repository answers with <c>repos.granted</c>. The decisions are <see cref="RepoLock"/>'s.</summary>
public sealed class ClaimReposStep(ILogger<ClaimReposStep> logger, IEntityStore entities, RepoLock repoLock) : ActivityStep(logger, entities)
{
    /// <summary>The activity id the chart's <c>awaitingRepos</c> state names.</summary>
    public const string Id = "claim-repos";

    /// <inheritdoc />
    protected override Task<ActivityResult> Run(ActivityContext ctx, CancellationToken ct) => repoLock.ClaimHold(ctx);
}
