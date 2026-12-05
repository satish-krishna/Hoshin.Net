using Hoshin.Workflows.Activities;
using Microsoft.Extensions.Logging;
using Shokunin.Statecharts.Runtime;

namespace Hoshin.Workflows.Steps;

/// <summary>
/// The entry activity (<c>request-run</c>) of every Kata step state. It reconciles with git and either raises <c>draft.changedAfterAccept</c> or settles
/// with a <c>run</c> request, which the Kata Workbench finds and runs. The decisions are <see cref="RunRequester"/>'s.
/// </summary>
public sealed class RequestRunStep(ILogger<RequestRunStep> logger, IEntityStore entities, RunRequester requester) : ActivityStep(logger, entities)
{
    /// <summary>The activity id the chart's Kata states name.</summary>
    public const string Id = "request-run";

    /// <inheritdoc />
    protected override Task<ActivityResult> Run(ActivityContext ctx, CancellationToken ct) => Task.FromResult(requester.Request(ctx));
}
