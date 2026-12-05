using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shokunin.Modules.Entities.Domain;
using Shokunin.SharedKernel;
using Shokunin.Statecharts.Runtime;

namespace Hoshin.Workflows.Steps;

/// <summary>
/// How an activity reaches another entity in the same host: commands through Shokunin's idempotent intake (the one the HTTP endpoint uses), reads
/// from the entity store, and idempotent creation. Shokunin's services are scoped, so each call resolves them in a fresh scope.
/// </summary>
public sealed partial class EntityCommands(IServiceScopeFactory scopes, ILogger<EntityCommands> logger)
{
    /// <summary>
    /// Submits <paramref name="evt"/> to <paramref name="entityId"/> under <paramref name="commandId"/> (lowercased: NTFS folds case) and returns
    /// the status. <c>Pending</c>, <c>InFlight</c>, <c>Deferred</c> and <c>Applied</c> mean the receiver has the command or has applied it; <c>DroppedUnhandled</c>
    /// means the receiver was settled in a state that takes no such command, which a sender treats as nothing to do. A refusal or any other status throws.
    /// There is no retry: one command is one id, and a replay of the id is absorbed by the intake.
    /// </summary>
    public async Task<CommandStatus> Submit(string commandId, string entityId, string evt, JsonObject? payload)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commandId);
        ArgumentException.ThrowIfNullOrWhiteSpace(entityId);
        ArgumentException.ThrowIfNullOrWhiteSpace(evt);

        var id = commandId.ToLowerInvariant();
        using var scope = scopes.CreateScope();
        var submitter = scope.ServiceProvider.GetRequiredService<CommandSubmitter>();
        var result = await submitter.Submit(new SubmitCommandCommand(id, entityId, evt, payload), CancellationToken.None);
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException($"Command {id} ({evt} -> {entityId}) was refused: {result.Error!.Message}");
        }

        var status = result.Value!.Status;
        if (status is not (CommandStatus.Pending or CommandStatus.InFlight or CommandStatus.Deferred or CommandStatus.Applied or CommandStatus.DroppedUnhandled))
        {
            throw new InvalidOperationException($"Command {id} ({evt} -> {entityId}) ended as {status}: {result.Value.Detail}");
        }

        LogSubmitted(logger, id, evt, entityId, status);
        return status;
    }

    /// <summary>The current state of <paramref name="entityId"/>, or null when no such entity exists.</summary>
    public string? StateOf(string entityId)
    {
        using var scope = scopes.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IEntityStore>().Load(entityId)?.State;
    }

    /// <summary>Creates the entity when it does not exist. Two creators racing for one id both end with the entity: the loser's conflict is the success.</summary>
    public async Task Ensure(string entityId, string definitionId, JsonObject data)
    {
        using var scope = scopes.CreateScope();
        if (scope.ServiceProvider.GetRequiredService<IEntityStore>().Load(entityId) is not null)
        {
            return;
        }

        var creator = scope.ServiceProvider.GetRequiredService<EntityCreator>();
        var result = await creator.Create(new CreateEntityCommand(entityId, definitionId, null, data), CancellationToken.None);
        if (!result.IsSuccess && result.Error!.Kind != ErrorKind.Conflict)
        {
            throw new InvalidOperationException($"Could not create {definitionId} entity {entityId}: {result.Error.Message}");
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Command {CommandId} {Event} -> {Entity}: {Status}")]
    private static partial void LogSubmitted(ILogger logger, string commandId, string @event, string entity, CommandStatus status);
}
