using Hoshin.Workflows.Activities;
using Microsoft.Extensions.Logging;
using Shokunin.Statecharts.Runtime;

namespace Hoshin.Workflows.Steps;

/// <summary>The entry activity (<c>repo-grant</c>) of the repository's <c>granting</c> state. The decisions are <see cref="RepoLock"/>'s.</summary>
public sealed class RepoGrantStep(ILogger<RepoGrantStep> logger, IEntityStore entities, RepoLock repoLock) : ActivityStep(logger, entities)
{
    /// <summary>The activity id the chart's <c>granting</c> state names.</summary>
    public const string Id = "repo-grant";

    /// <inheritdoc />
    protected override Task<ActivityResult> Run(ActivityContext ctx, CancellationToken ct) => repoLock.Grant(ctx);
}
