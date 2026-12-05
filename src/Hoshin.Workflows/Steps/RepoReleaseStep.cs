using Hoshin.Workflows.Activities;
using Microsoft.Extensions.Logging;
using Shokunin.Statecharts.Runtime;

namespace Hoshin.Workflows.Steps;

/// <summary>The entry activity (<c>repo-release</c>) of the repository's <c>releasing</c> state. The decisions are <see cref="RepoLock"/>'s.</summary>
public sealed class RepoReleaseStep(ILogger<RepoReleaseStep> logger, IEntityStore entities, RepoLock repoLock) : ActivityStep(logger, entities)
{
    /// <summary>The activity id the chart's <c>releasing</c> state names.</summary>
    public const string Id = "repo-release";

    /// <inheritdoc />
    protected override Task<ActivityResult> Run(ActivityContext ctx, CancellationToken ct) => Task.FromResult(repoLock.Release(ctx));
}
