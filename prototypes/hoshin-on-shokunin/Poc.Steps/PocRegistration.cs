using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using WorkflowCore.Interface;
using WorkflowCore.Models;

namespace Poc.Steps;

/// <summary>Registers the POC's activity workflows: one single-step workflow per activity id the statecharts name.</summary>
public static class PocRegistration
{
    private static readonly (string Id, Type Step)[] Activities =
    [
        ("request-draft", typeof(RequestDraftRun)),
        ("request-scaffold", typeof(RequestScaffoldRun)),
        ("request-write-tests", typeof(RequestWriteTestsRun)),
        ("request-implement", typeof(RequestImplementRun)),
        ("judge-draft", typeof(JudgeDraftStep)),
        ("accept", typeof(AcceptStep)),
        ("judge-scaffold", typeof(JudgeScaffoldStep)),
        ("judge-red", typeof(JudgeRedStep)),
        ("judge-green", typeof(JudgeGreenStep)),
        ("claim-repo", typeof(ClaimRepoStep)),
        ("release-finish", typeof(ReleaseAndFinishStep)),
        ("release-quiet", typeof(ReleaseQuietlyStep)),
        ("repo-grant", typeof(RepoGrantStep)),
        ("repo-queue", typeof(RepoQueueStep)),
        ("repo-release", typeof(RepoReleaseStep)),
    ];

    public static IServiceCollection AddPocSteps(this IServiceCollection services, PocOptions options)
    {
        services.AddSingleton(options);
        services.AddSingleton<InProcessCommands>();
        foreach (var (_, step) in Activities) services.AddTransient(step);
        return services;
    }

    public static void RegisterPocWorkflows(this IWorkflowRegistry registry)
    {
        foreach (var (id, step) in Activities)
        {
            var definition = new WorkflowDefinition { Id = id, Version = 1, DataType = typeof(JsonObject) };
            var workflowStep = (WorkflowStep)Activator.CreateInstance(typeof(WorkflowStep<>).MakeGenericType(step))!;
            workflowStep.Id = 0;
            workflowStep.Name = id;
            workflowStep.ExternalId = id;
            workflowStep.ErrorBehavior = WorkflowErrorHandling.Terminate;
            definition.Steps.Add(workflowStep);
            registry.RegisterWorkflow(definition);
        }
    }
}
