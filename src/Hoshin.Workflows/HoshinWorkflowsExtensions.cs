using Shokunin.Hosting;

namespace Hoshin.Workflows;

/// <summary>Registers the Hoshin activity steps and statechart definitions with a Shokunin host.</summary>
public static class HoshinWorkflowsExtensions
{
    /// <summary>Registers the Hoshin workflows. Nothing is registered yet.</summary>
    public static IShokuninBuilder AddHoshinWorkflows(this IShokuninBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder;
    }
}
