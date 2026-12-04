using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Shokunin.Statecharts.Durable;
using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace Poc.Steps;

/// <summary>What one activity hands back: the event to raise on the entity and the data to merge with it. A null outcome raises nothing.</summary>
public sealed record StepOutcome(string Event, JsonObject? Payload = null);

/// <summary>What an activity is started with: the entity's id, its data at launch, and the entity's seq at launch (the launch epoch).</summary>
public sealed class StepContext(string entityId, long seq, JsonObject data)
{
    public string EntityId { get; } = entityId;
    public long Seq { get; } = seq;
    public JsonObject Data { get; } = data;

    public string Str(string name) => Data[name]?.GetValue<string>() ?? throw new InvalidOperationException($"Entity data has no '{name}'.");
    public string? OptStr(string name) => Data[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    public int Int(string name, int fallback = 0) => Data[name] is JsonValue v && v.TryGetValue<int>(out var i) ? i : fallback;
    public bool Bool(string name) => Data[name] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    public JsonObject? Obj(string name) => Data[name] as JsonObject;
}

/// <summary>
/// Base for every POC activity. An exception never escapes: Shokunin marks an entity Failed (terminal) when an activity workflow
/// terminates, so a failure becomes the <c>step.error</c> event instead, which the charts route to <c>stuck</c>.
/// </summary>
public abstract class PocStep(ILogger logger) : StepBodyAsync
{
    protected ILogger Log { get; } = logger;

    protected abstract Task<StepOutcome?> Run(StepContext ctx);

    public sealed override async Task<ExecutionResult> RunAsync(IStepExecutionContext context)
    {
        var seed = (JsonObject)context.Workflow.Data;
        var entityId = seed["entityId"]!.GetValue<string>();
        var data = seed["data"]?.AsObject() ?? new JsonObject();
        ActivityConventions.TryParseReference(context.Workflow.Reference, out _, out var seq);

        StepOutcome? outcome;
        try
        {
            outcome = await Run(new StepContext(entityId, seq, data));
        }
        catch (Exception ex)
        {
            Log.LogError(ex, "{Step} failed for {Entity}", GetType().Name, entityId);
            outcome = new StepOutcome("step.error", new JsonObject { ["lastError"] = $"{GetType().Name}: {ex.Message}" });
        }

        if (outcome is not null)
        {
            seed["event"] = outcome.Event;
            if (outcome.Payload is not null) seed["payload"] = outcome.Payload;
            Log.LogInformation("{Step} for {Entity} (seq {Seq}) -> {Event}", GetType().Name, entityId, seq, outcome.Event);
        }
        else
        {
            Log.LogInformation("{Step} for {Entity} (seq {Seq}) finished without an event", GetType().Name, entityId, seq);
        }
        return ExecutionResult.Next();
    }
}
