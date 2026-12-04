using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Shokunin.Statecharts.Durable;
using Shokunin.Statecharts.Runtime;
using Shokunin.Workflows.Steps;
using WorkflowCore.Interface;

namespace Hoshin.Workflows.Activities;

/// <summary>The launch seed Shokunin starts an activity workflow with.</summary>
public sealed record ActivitySeed(string EntityId, JsonObject Data);

/// <summary>What the activity writes at the workflow root: <c>event</c> and <c>payload</c>, which Shokunin turns into the entity's next transition.</summary>
public sealed record ActivityOutput(string? Event, JsonObject? Payload);

/// <summary>
/// Base for every Hoshin activity. An exception never escapes: Shokunin marks an entity Failed (terminal) when an activity workflow
/// terminates, so a failure becomes the <c>step.error</c> event instead, which the charts route to a state that can be retried.
/// </summary>
public abstract partial class ActivityStep(ILogger logger, IEntityStore entities) : SchemaStep<ActivitySeed, ActivityOutput>
{
    /// <summary>Runs the activity. Activities are launched at least once, so this must be idempotent on the entity, the task and the git state it reads.</summary>
    protected abstract Task<ActivityResult> Run(ActivityContext ctx, CancellationToken ct);

    /// <inheritdoc />
    protected sealed override async Task<ActivityOutput> Execute(ActivitySeed input, IStepExecutionContext ctx)
    {
        string? state = null;
        try
        {
            if (!ActivityConventions.TryParseReference(ctx.Workflow.Reference, out _, out var seq))
            {
                throw new InvalidOperationException($"Workflow reference '{ctx.Workflow.Reference}' is not an activity reference.");
            }

            var entity = entities.Load(input.EntityId)
                ?? throw new InvalidOperationException($"Entity '{input.EntityId}' does not exist.");
            state = entity.State;
            if (entity.Seq != seq)
            {
                // A handled external command moved the entity after launch; the epoch gate drops this result, so the side effects must not run.
                LogSuperseded(logger, GetType().Name, input.EntityId, seq, entity.Seq);
                return new ActivityOutput(null, null);
            }

            var result = await Run(new ActivityContext(input.EntityId, seq, state, input.Data), ctx.CancellationToken);
            return new ActivityOutput(result.Event, result.Payload);
        }
        catch (OperationCanceledException) when (ctx.CancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogStepFailed(logger, ex, GetType().Name, input.EntityId, state);
            var payload = new JsonObject { ["lastError"] = $"{ex.GetType().Name}: {ex.Message}" };
            if (state is not null)
            {
                payload["stuckFrom"] = state;
            }

            return new ActivityOutput("step.error", payload);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "{Step} failed for {Entity} in {State}")]
    private static partial void LogStepFailed(ILogger logger, Exception ex, string step, string entity, string? state);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Step} for {Entity} was superseded (launched at seq {LaunchSeq}, entity is at {CurrentSeq}); not run")]
    private static partial void LogSuperseded(ILogger logger, string step, string entity, long launchSeq, long currentSeq);
}
