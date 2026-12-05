using System.Text.Json.Nodes;

namespace Hoshin.Workflows.Activities;

/// <summary>What an activity runs with: the entity it was launched for, the launch epoch, the state it was launched for, and the entity's data at launch.</summary>
public sealed class ActivityContext(string entityId, long seq, string state, JsonObject data)
{
    /// <summary>The id of the entity the activity was launched for.</summary>
    public string EntityId { get; } = entityId;

    /// <summary>The entity's <c>Seq</c> at launch (the launch epoch), the same value Shokunin stamps on the activity's reference.</summary>
    public long Seq { get; } = seq;

    /// <summary>The state the activity was launched for.</summary>
    public string State { get; } = state;

    /// <summary>The entity's data at launch.</summary>
    public JsonObject Data { get; } = data;

    /// <summary>A required string field. Throws when it is absent or not a string.</summary>
    public string Str(string name) =>
        OptStr(name) ?? throw new InvalidOperationException($"Entity data has no string '{name}'.");

    /// <summary>A string field, or null when it is absent or not a string.</summary>
    public string? OptStr(string name) => Data[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    /// <summary>An integer field, or <paramref name="fallback"/> when it is absent or not an integer.</summary>
    public int Int(string name, int fallback = 0) => Data[name] is JsonValue v && v.TryGetValue<int>(out var i) ? i : fallback;

    /// <summary>An object field, or null when it is absent or not an object.</summary>
    public JsonObject? Obj(string name) => Data[name] as JsonObject;

    /// <summary>The key of the run the entity currently holds (<c>run.key</c>), or null when it holds none. Every judge writes it back as <c>judgedKey</c>.</summary>
    public string? RunKey => Obj("run")?["key"] is JsonValue v && v.TryGetValue<string>(out var key) ? key : null;
}
