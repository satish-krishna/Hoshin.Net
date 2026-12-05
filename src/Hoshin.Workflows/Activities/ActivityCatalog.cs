using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Shokunin.Hosting;
using Shokunin.Modules.Definitions.Contracts;

namespace Hoshin.Workflows.Activities;

/// <summary>
/// Registers activities and statecharts with a Shokunin host and publishes them to the catalog on start. Each activity is a step type
/// plus a single-step workflow definition with the same id,
/// which a statechart names in a state's <c>activity</c> field.
/// </summary>
public static partial class ActivityCatalog
{
    /// <summary>
    /// Records <paramref name="id"/> and <paramref name="step"/>, registers the step with Shokunin, and arranges for the single-step
    /// workflow definition to be published to the catalog on host start when the catalog does not hold this exact text.
    /// </summary>
    public static IShokuninBuilder Register(IShokuninBuilder b, string id, Type step)
    {
        ArgumentNullException.ThrowIfNull(b);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(step);

        var entries = EntriesOf(b);

        if (!entries.Ids.Add(id))
        {
            throw new InvalidOperationException($"Activity '{id}' is already registered.");
        }

        return b.AddStep(id, step);
    }

    /// <summary>
    /// Arranges for the statechart <paramref name="json"/> to be published to the catalog under <paramref name="entityType"/> on host start when the
    /// catalog does not hold this exact text. Charts publish after every activity workflow, so a chart never names a workflow the catalog lacks.
    /// </summary>
    public static IShokuninBuilder RegisterChart(IShokuninBuilder b, string entityType, string json)
    {
        ArgumentNullException.ThrowIfNull(b);
        ArgumentException.ThrowIfNullOrWhiteSpace(entityType);
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        if (!EntriesOf(b).Charts.TryAdd(entityType, json))
        {
            throw new InvalidOperationException($"Chart '{entityType}' is already registered.");
        }

        return b;
    }

    private static ActivityEntries EntriesOf(IShokuninBuilder b)
    {
        var entries = b.Services.Select(d => d.ImplementationInstance).OfType<ActivityEntries>().FirstOrDefault();
        if (entries is null)
        {
            entries = new ActivityEntries();
            b.Services.AddSingleton(entries);
            // Registered before Shokunin's own runtime service, so the definitions are in the catalog when it loads workflows.
            b.Services.AddHostedService<ActivityPublisher>();
        }

        return entries;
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

        public SortedDictionary<string, string> Charts { get; } = new(StringComparer.Ordinal);
    }

    internal sealed partial class ActivityPublisher(IServiceScopeFactory scopes, ActivityEntries entries, ILogger<ActivityPublisher> logger) : IHostedService
    {
        public async Task StartAsync(CancellationToken cancellationToken)
        {
            using var scope = scopes.CreateScope();
            var catalog = scope.ServiceProvider.GetRequiredService<IDefinitionCatalog>();
            foreach (var id in entries.Ids)
            {
                await Publish(catalog, id, "Workflow", DefinitionText(id), cancellationToken);
            }

            foreach (var (entityType, json) in entries.Charts)
            {
                await Publish(catalog, entityType, "Statechart", json, cancellationToken);
            }
        }

        /// <summary>
        /// Publishes <paramref name="text"/> and logs only when that minted a version. The catalog answers with its existing version when the text
        /// is unchanged and mints a new one when it differs, so an edited chart or activity workflow reaches a store that already holds the old one.
        /// </summary>
        private async Task Publish(IDefinitionCatalog catalog, string id, string kind, string text, CancellationToken cancellationToken)
        {
            var before = (await catalog.Read(id, null, cancellationToken))?.Version;
            var published = await catalog.PublishAndRead(id, kind, text, cancellationToken);
            if (published.Version != before)
            {
                LogPublished(logger, id, kind, published.Version);
            }
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        [LoggerMessage(Level = LogLevel.Information, Message = "Published {Kind} {Id} as catalog version {Version}")]
        private static partial void LogPublished(ILogger logger, string id, string kind, int version);
    }
}
