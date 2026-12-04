using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Shokunin.Hosting;
using Shokunin.Modules.Definitions.Contracts;

namespace Hoshin.Workflows.Activities;

/// <summary>
/// Registers activities with a Shokunin host. Each activity is a step type plus a single-step workflow definition with the same id,
/// which a statechart names in a state's <c>activity</c> field.
/// </summary>
public static partial class ActivityCatalog
{
    /// <summary>
    /// Records <paramref name="id"/> and <paramref name="step"/>, registers the step with Shokunin, and arranges for the single-step
    /// workflow definition to be published to the catalog on host start when the catalog does not already hold it.
    /// </summary>
    public static IShokuninBuilder Register(IShokuninBuilder b, string id, Type step)
    {
        ArgumentNullException.ThrowIfNull(b);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(step);

        var entries = b.Services.Select(d => d.ImplementationInstance).OfType<ActivityEntries>().FirstOrDefault();
        if (entries is null)
        {
            entries = new ActivityEntries();
            b.Services.AddSingleton(entries);
            // Registered before Shokunin's own runtime service, so the definitions are in the catalog when it loads workflows.
            b.Services.AddHostedService<ActivityPublisher>();
        }

        if (!entries.Ids.Add(id))
        {
            throw new InvalidOperationException($"Activity '{id}' is already registered.");
        }

        return b.AddStep(id, step);
    }

    /// <summary>The text of the single-step workflow published for an activity.</summary>
    internal static string DefinitionText(string id) =>
        new JsonObject
        {
            ["id"] = id,
            ["version"] = 1,
            ["steps"] = new JsonArray(new JsonObject { ["id"] = id, ["stepType"] = id }),
        }.ToJsonString();

    internal sealed class ActivityEntries
    {
        public SortedSet<string> Ids { get; } = new(StringComparer.Ordinal);
    }

    internal sealed partial class ActivityPublisher(IServiceScopeFactory scopes, ActivityEntries entries, ILogger<ActivityPublisher> logger) : IHostedService
    {
        public async Task StartAsync(CancellationToken cancellationToken)
        {
            using var scope = scopes.CreateScope();
            var catalog = scope.ServiceProvider.GetRequiredService<IDefinitionCatalog>();
            foreach (var id in entries.Ids)
            {
                if (await catalog.Read(id, null, cancellationToken) is not null)
                {
                    continue;
                }

                var published = await catalog.PublishAndRead(id, "Workflow", DefinitionText(id), cancellationToken);
                LogPublished(logger, id, published.Version);
            }
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        [LoggerMessage(Level = LogLevel.Information, Message = "Published activity workflow {Id} as catalog version {Version}")]
        private static partial void LogPublished(ILogger logger, string id, int version);
    }
}
