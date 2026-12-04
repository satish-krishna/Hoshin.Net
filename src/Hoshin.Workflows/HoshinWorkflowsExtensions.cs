using Hoshin.Workflows.Activities;
using Hoshin.Workflows.Definitions;
using Shokunin.Hosting;

namespace Hoshin.Workflows;

/// <summary>Registers the Hoshin activity steps and statechart definitions with a Shokunin host.</summary>
public static class HoshinWorkflowsExtensions
{
    /// <summary>
    /// Registers the Hoshin workflows. Each activity is added here with <see cref="ActivityCatalog.Register"/> as its task lands.
    /// The two charts are published on host start when the catalog lacks them.
    /// </summary>
    public static IShokuninBuilder AddHoshinWorkflows(this IShokuninBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        foreach (var (entityType, json) in TrackDefinitions.All)
        {
            ActivityCatalog.RegisterChart(builder, entityType, json);
        }

        return builder;
    }
}
