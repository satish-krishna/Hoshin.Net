using System.Reflection;

namespace Hoshin.Workflows.Definitions;

/// <summary>The statecharts Hoshin publishes, read from the assembly's embedded resources.</summary>
public static class TrackDefinitions
{
    private static readonly string[] EntityTypes = ["hoshin-light", "hoshin-repo"];

    /// <summary>Every chart as its entity type (which is also its catalog id) and its JSON text.</summary>
    public static IReadOnlyList<(string EntityType, string Json)> All { get; } = [.. EntityTypes.Select(type => (type, Read(type)))];

    private static string Read(string entityType)
    {
        var name = $"{typeof(TrackDefinitions).Namespace}.{entityType}.statechart.json";
        using var stream = typeof(TrackDefinitions).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Embedded chart '{name}' is missing from {typeof(TrackDefinitions).Assembly.GetName().Name}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
