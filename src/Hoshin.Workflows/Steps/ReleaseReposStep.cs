using Hoshin.Workflows.Activities;
using Microsoft.Extensions.Logging;
using Shokunin.Statecharts.Runtime;

namespace Hoshin.Workflows.Steps;

/// <summary>The entry activity (<c>release-repos</c>) of <c>done</c>, <c>stopped</c> and <c>draftDecision</c>: releases the product repository and settles. The decisions are <see cref="RepoLock"/>'s.</summary>
public sealed class ReleaseReposStep(ILogger<ReleaseReposStep> logger, IEntityStore entities, RepoLock repoLock) : ActivityStep(logger, entities)
{
    /// <summary>The activity id the chart's release states name.</summary>
    public const string Id = "release-repos";

    /// <inheritdoc />
    protected override Task<ActivityResult> Run(ActivityContext ctx, CancellationToken ct) => repoLock.ReleaseHold(ctx);
}
