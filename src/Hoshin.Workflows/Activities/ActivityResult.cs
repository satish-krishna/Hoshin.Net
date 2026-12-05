using System.Text.Json.Nodes;

namespace Hoshin.Workflows.Activities;

/// <summary>
/// What an activity hands back: the event to raise on the entity and the data to merge into it. A null <see cref="Event"/> settles the
/// entity in its current state, which Shokunin reports as <c>activity.settled</c>.
/// </summary>
public sealed record ActivityResult(string? Event, JsonObject? Payload)
{
    /// <summary>Raises <paramref name="evt"/> on the entity, merging <paramref name="payload"/> into its data.</summary>
    public static ActivityResult Raise(string evt, JsonObject? payload = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(evt);
        return new ActivityResult(evt, payload);
    }

    /// <summary>Raises no event: the entity rests in its current state with <paramref name="payload"/> merged into its data.</summary>
    public static ActivityResult Settle(JsonObject? payload = null) => new(null, payload);
}
