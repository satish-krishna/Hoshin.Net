using Hoshin.Workflow.Changes;
using Hoshin.Workflow.Common;
using Hoshin.Workflow.Documents;
using Hoshin.Workflow.Engine;
using Hoshin.Workflow.Git;
using Hoshin.Workflow.Workspace;
using Hoshin.Workflows.Activities;
using Hoshin.Workflows.Definitions;
using Hoshin.Workflows.Git;
using Hoshin.Workflows.Steps;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shokunin.Hosting;

namespace Hoshin.Workflows;

/// <summary>Registers the Hoshin activity steps and statechart definitions with a Shokunin host.</summary>
public static class HoshinWorkflowsExtensions
{
    /// <summary>
    /// Registers the Hoshin workflows. Each activity is added here with <see cref="ActivityCatalog.Register"/> as its task lands.
    /// The two charts are published on host start when the catalog lacks them.
    /// The git roles are the process-backed <see cref="ProcessGitClient"/>, one instance behind every role; a host that registers its own roles first keeps them.
    /// </summary>
    public static IShokuninBuilder AddHoshinWorkflows(this IShokuninBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        foreach (var (entityType, json) in TrackDefinitions.All)
        {
            ActivityCatalog.RegisterChart(builder, entityType, json);
        }

        ActivityCatalog.Register(builder, RequestRunStep.Id, typeof(RequestRunStep));
        ActivityCatalog.Register(builder, JudgeDraftStep.Id, typeof(JudgeDraftStep));
        ActivityCatalog.Register(builder, ClaimReposStep.Id, typeof(ClaimReposStep));
        ActivityCatalog.Register(builder, ReleaseReposStep.Id, typeof(ReleaseReposStep));
        ActivityCatalog.Register(builder, RepoGrantStep.Id, typeof(RepoGrantStep));
        ActivityCatalog.Register(builder, RepoQueueStep.Id, typeof(RepoQueueStep));
        ActivityCatalog.Register(builder, RepoReleaseStep.Id, typeof(RepoReleaseStep));
        ActivityCatalog.Register(builder, TaskStartStep.Id, typeof(TaskStartStep));
        ActivityCatalog.Register(builder, JudgeScaffoldStep.Id, typeof(JudgeScaffoldStep));
        ActivityCatalog.Register(builder, JudgeRedStep.Id, typeof(JudgeRedStep));
        ActivityCatalog.Register(builder, JudgeGreenStep.Id, typeof(JudgeGreenStep));
        ActivityCatalog.Register(builder, JudgeReviewStep.Id, typeof(JudgeReviewStep));
        ActivityCatalog.Register(builder, PublishStep.Id, typeof(PublishStep));

        var services = builder.Services;
        services.TryAddSingleton<ICommandRunner, ProcessCommandRunner>();
        services.TryAddSingleton<ProcessGitClient>();
        services.TryAddSingleton<IGitQuery>(p => p.GetRequiredService<ProcessGitClient>());
        services.TryAddSingleton<IGitStatus>(p => p.GetRequiredService<ProcessGitClient>());
        services.TryAddSingleton<IGitBranches>(p => p.GetRequiredService<ProcessGitClient>());
        services.TryAddSingleton<IGitCommitter>(p => p.GetRequiredService<ProcessGitClient>());
        services.TryAddSingleton<IGitDiff>(p => p.GetRequiredService<ProcessGitClient>());
        services.TryAddSingleton<ChangeGit>();
        services.TryAddSingleton<Reconcile>();
        services.TryAddSingleton<IJsonSchemaValidator, EmbeddedSchemaValidator>();
        services.TryAddSingleton<IFileSystem, PhysicalFileSystem>();
        services.TryAddSingleton<PlanBaseRules>();
        services.TryAddSingleton<PlanReader>();
        services.TryAddSingleton<IntentReader>();
        services.TryAddSingleton<SpecReader>();
        services.TryAddSingleton<CrossChecker>();
        services.TryAddSingleton<RunRequester>();
        services.TryAddSingleton<EntityCommands>();
        services.TryAddSingleton<RepoLock>();
        services.TryAddSingleton<DraftJudge>();
        services.TryAddSingleton<IAllowListedCommandRunner, AllowListedCommandRunner>();
        services.TryAddSingleton<TaskCommits>();
        services.TryAddSingleton<TaskStarter>();
        services.TryAddSingleton<ScaffoldJudge>();
        services.TryAddSingleton<RedJudge>();
        services.TryAddSingleton<GreenJudge>();
        services.TryAddSingleton<ChangeRecordStore>();
        services.TryAddSingleton<MarkerReader>();
        services.TryAddSingleton<ScopeRules>();
        services.TryAddSingleton<ReviewJudge>();
        services.TryAddSingleton<ReviewReader>();
        services.TryAddSingleton<IPullRequestClient, GhPullRequestClient>();
        services.TryAddSingleton<IGitRunner>(p => p.GetRequiredService<ProcessGitClient>());
        services.TryAddSingleton<BranchPublisher>();
        return builder;
    }
}
