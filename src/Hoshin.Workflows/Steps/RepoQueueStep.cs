using Hoshin.Workflows.Activities;
using Microsoft.Extensions.Logging;
using Shokunin.Statecharts.Runtime;

namespace Hoshin.Workflows.Steps;

/// <summary>The entry activity (<c>repo-queue</c>) of the repository's <c>queueing</c> state. The decisions are <see cref="RepoLock"/>'s.</summary>
public sealed class RepoQueueStep(ILogger<RepoQueueStep> logger, IEntityStore entities, RepoLock repoLock) : ActivityStep(logger, entities)
{
    /// <summary>The activity id the chart's <c>queueing</c> state names.</summary>
    public const string Id = "repo-queue";

    /// <inheritdoc />
    protected override Task<ActivityResult> Run(ActivityContext ctx, CancellationToken ct) => repoLock.Queue(ctx);
}
