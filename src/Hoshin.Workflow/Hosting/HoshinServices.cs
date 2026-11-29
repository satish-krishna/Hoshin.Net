using Hoshin.Workflow.Baseline;
using Hoshin.Workflow.Changes;
using Hoshin.Workflow.Common;
using Hoshin.Workflow.Documents;
using Hoshin.Workflow.Driver;
using Hoshin.Workflow.Engine;
using Hoshin.Workflow.Events;
using Hoshin.Workflow.Events.Steps;
using Hoshin.Workflow.Git;
using Hoshin.Workflow.Red;
using Hoshin.Workflow.Workspace;

namespace Hoshin.Workflow.Hosting;

/// <summary>
/// The library's composition root: wires every workflow service once, so the CLI, the hook adapters and any other host
/// (for example a Microsoft Agent Framework host) use the same graph. Harness adapters add their own types on top.
/// </summary>
public sealed class HoshinServices
{
    private readonly Lazy<MarkerReader> _markerReader;
    private readonly Lazy<ChangeRecordStore> _changeRecords;
    private readonly Lazy<FrontMatterEdit> _frontMatterEdit;
    private readonly Lazy<CrossChecker> _crossChecker;
    private readonly Lazy<ScopeRules> _scopeRules;
    private readonly Lazy<IntentReader> _intentReader;
    private readonly Lazy<SpecReader> _specReader;
    private readonly Lazy<PlanReader> _planReader;
    private readonly Lazy<BuildLogReader> _buildLogReader;
    private readonly Lazy<ReviewReader> _reviewReader;
    private readonly Lazy<IDocumentReader> _documentReader;
    private readonly Lazy<IWorkspaceResolver> _resolver;
    private readonly Lazy<AppService> _apps;
    private readonly Lazy<BranchChecker> _branchChecker;
    private readonly Lazy<ChangeLocator> _changeLocator;
    private readonly Lazy<ProgressService> _progress;
    private readonly Lazy<FixStateService> _fixState;
    private readonly Lazy<ChangePlacer> _changePlacer;
    private readonly Lazy<FinishedChecker> _finishedChecker;
    private readonly Lazy<ChangeListService> _changeList;
    private readonly Lazy<ChangeStateService> _changeState;
    private readonly Lazy<StaleChecker> _staleChecker;
    private readonly Lazy<DocumentCheckService> _documentChecker;
    private readonly Lazy<Committer> _committer;
    private readonly Lazy<ChangeRenameService> _changeRename;
    private readonly Lazy<ChangeRemoveService> _changeRemove;
    private readonly Lazy<HookConfigService> _hookConfig;
    private readonly Lazy<LedgerStore> _ledger;
    private readonly Lazy<HookScriptExporter> _hookScripts;
    private readonly Lazy<HookProcessRunner> _hookProcess;
    private readonly Lazy<EventContextFactory> _eventContext;
    private readonly Lazy<BaselineStore> _baselineStore;
    private readonly Lazy<BaselineApprovals> _baselineApprovals;
    private readonly Lazy<BaselineTaker> _baselineTaker;
    private readonly Lazy<RedRecorder> _redRecorder;
    private readonly Lazy<RedVerdictService> _redVerdict;
    private readonly Lazy<BuildStartStep> _buildStartStep;
    private readonly Lazy<EventRunner> _eventRunner;
    private readonly Lazy<IAllowListedCommandRunner> _allowListedRunner;
    private readonly Lazy<BuildLogWriter> _buildLogWriter;
    private readonly Lazy<IWorkspaceLocator> _workspaceLocator;
    private readonly Lazy<IWorkflowEventBridge> _workflowEventBridge;
    private readonly Lazy<ITaskRepoResolver> _taskRepoResolver;
    private readonly Lazy<ITaskEvaluator> _taskEvaluator;
    private readonly Lazy<ICheckRunner> _checkRunner;
    private readonly Lazy<IApprovalRecorder> _approvalRecorder;
    private readonly Lazy<IPublisher> _publisher;
    private readonly Lazy<IDocumentCommitter> _documentCommitter;
    private readonly Lazy<IWorkflowRunner> _workflowRunner;
    private readonly Lazy<WorkflowStateReader> _workflowStateReader;
    private readonly Lazy<IChangeStarter> _changeStarter;
    private readonly Lazy<StepAdvancer> _stepAdvancer;
    private readonly Lazy<WorkSubmitter> _workSubmitter;
    private readonly Lazy<DecisionApplier> _decisionApplier;
    private readonly Lazy<TaskRestarter> _taskRestarter;
    private readonly Lazy<TaskOverrider> _taskOverrider;
    private readonly Lazy<ChangeAbandoner> _changeAbandoner;

    public TimeProvider TimeProvider { get; }
    public IFileSystem FileSystem { get; }
    public IJsonSchemaValidator SchemaValidator { get; }
    public ICommandRunner CommandRunner { get; }
    public IGitClient Git { get; }
    public IPullRequestClient PullRequests { get; }

    public MarkerReader MarkerReader => _markerReader.Value;
    public ChangeRecordStore ChangeRecords => _changeRecords.Value;
    public FrontMatterEdit FrontMatterEdit => _frontMatterEdit.Value;
    public CrossChecker CrossChecker => _crossChecker.Value;
    public ScopeRules ScopeRules => _scopeRules.Value;
    public IntentReader IntentReader => _intentReader.Value;
    public SpecReader SpecReader => _specReader.Value;
    public PlanReader PlanReader => _planReader.Value;
    public BuildLogReader BuildLogReader => _buildLogReader.Value;
    public ReviewReader ReviewReader => _reviewReader.Value;
    public IDocumentReader DocumentReader => _documentReader.Value;
    public IWorkspaceResolver Resolver => _resolver.Value;
    public AppService Apps => _apps.Value;
    public BranchChecker BranchChecker => _branchChecker.Value;
    public ChangeLocator ChangeLocator => _changeLocator.Value;
    public ProgressService Progress => _progress.Value;
    public FixStateService FixState => _fixState.Value;
    public ChangePlacer ChangePlacer => _changePlacer.Value;
    public FinishedChecker FinishedChecker => _finishedChecker.Value;
    public ChangeListService ChangeList => _changeList.Value;
    public ChangeStateService ChangeState => _changeState.Value;
    public StaleChecker StaleChecker => _staleChecker.Value;
    public DocumentCheckService DocumentChecker => _documentChecker.Value;
    public IDocumentCheckService DocumentCheckService => _documentChecker.Value;
    public Committer Committer => _committer.Value;
    public ChangeRenameService ChangeRename => _changeRename.Value;
    public ChangeRemoveService ChangeRemove => _changeRemove.Value;
    public HookConfigService HookConfig => _hookConfig.Value;
    public LedgerStore Ledger => _ledger.Value;
    public HookScriptExporter HookScripts => _hookScripts.Value;
    public HookProcessRunner HookProcess => _hookProcess.Value;
    public EventContextFactory EventContext => _eventContext.Value;
    public BaselineStore BaselineStore => _baselineStore.Value;
    public BaselineApprovals BaselineApprovals => _baselineApprovals.Value;
    public BaselineTaker BaselineTaker => _baselineTaker.Value;
    public RedRecorder RedRecorder => _redRecorder.Value;
    public RedVerdictService RedVerdict => _redVerdict.Value;
    public BuildStartStep BuildStartStep => _buildStartStep.Value;
    public EventRunner EventRunner => _eventRunner.Value;
    public IAllowListedCommandRunner AllowListedRunner => _allowListedRunner.Value;
    public BuildLogWriter BuildLogWriter => _buildLogWriter.Value;
    public IWorkspaceLocator WorkspaceLocator => _workspaceLocator.Value;
    public IWorkflowEventBridge WorkflowEventBridge => _workflowEventBridge.Value;
    public ITaskRepoResolver TaskRepoResolver => _taskRepoResolver.Value;
    public ITaskEvaluator TaskEvaluator => _taskEvaluator.Value;
    public ICheckRunner CheckRunner => _checkRunner.Value;
    public IApprovalRecorder ApprovalRecorder => _approvalRecorder.Value;
    public IPublisher Publisher => _publisher.Value;
    public IDocumentCommitter DocumentCommitter => _documentCommitter.Value;
    public IWorkflowRunner WorkflowRunner => _workflowRunner.Value;
    public WorkflowStateReader WorkflowStateReader => _workflowStateReader.Value;
    public IChangeStarter ChangeStarter => _changeStarter.Value;
    public StepAdvancer StepAdvancer => _stepAdvancer.Value;
    public WorkSubmitter WorkSubmitter => _workSubmitter.Value;
    public DecisionApplier DecisionApplier => _decisionApplier.Value;

    public TaskRestarter TaskRestarter => _taskRestarter.Value;

    public TaskOverrider TaskOverrider => _taskOverrider.Value;

    public ChangeAbandoner ChangeAbandoner => _changeAbandoner.Value;

    public HoshinServices()
        : this(new EmbeddedSchemaValidator(), new ProcessCommandRunner(), TimeProvider.System, new PhysicalFileSystem())
    {
    }

    public HoshinServices(
        IJsonSchemaValidator schemaValidator,
        ICommandRunner commandRunner,
        TimeProvider timeProvider,
        IFileSystem fileSystem)
        : this(
            schemaValidator,
            commandRunner,
            new ProcessGitClient(commandRunner),
            new GhPullRequestClient(commandRunner),
            timeProvider,
            fileSystem)
    {
    }

    public HoshinServices(
        IJsonSchemaValidator schemaValidator,
        ICommandRunner commandRunner,
        IGitClient git,
        IPullRequestClient pullRequests,
        TimeProvider timeProvider,
        IFileSystem fileSystem)
    {
        TimeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        FileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        SchemaValidator = schemaValidator ?? throw new ArgumentNullException(nameof(schemaValidator));
        CommandRunner = commandRunner ?? throw new ArgumentNullException(nameof(commandRunner));
        Git = git ?? throw new ArgumentNullException(nameof(git));
        PullRequests = pullRequests ?? throw new ArgumentNullException(nameof(pullRequests));

        _markerReader = new(() => new MarkerReader(FileSystem));
        _changeRecords = new(() => new ChangeRecordStore(FileSystem));
        _frontMatterEdit = new(() => new FrontMatterEdit(FileSystem));
        _crossChecker = new(() => new CrossChecker());
        _scopeRules = new(() => new ScopeRules(ChangeRecords, MarkerReader, FileSystem));

        _intentReader = new(() => new IntentReader());
        _specReader = new(() => new SpecReader());
        _planReader = new(() => new PlanReader(SchemaValidator));
        _buildLogReader = new(() => new BuildLogReader(SchemaValidator));
        _reviewReader = new(() => new ReviewReader(SchemaValidator));
        _documentReader = new(() => new DocumentReader(SpecReader, PlanReader, BuildLogReader, ReviewReader));

        _resolver = new(() => new WorkspaceResolver(Git, Git, MarkerReader));
        _apps = new(() => new AppService(Git, MarkerReader));
        _branchChecker = new(() => new BranchChecker(Git));
        _changeLocator = new(() => new ChangeLocator(Git, Apps, MarkerReader));
        _progress = new(() => new ProgressService(PlanReader, BuildLogReader, MarkerReader));
        _fixState = new(() => new FixStateService(Git, PlanReader, BuildLogReader, MarkerReader));
        _changePlacer = new(() => new ChangePlacer(Git, Resolver, ChangeLocator, MarkerReader));
        _finishedChecker = new(() => new FinishedChecker(Git));
        _changeList = new(() => new ChangeListService(ChangePlacer, FinishedChecker));
        _changeState = new(() => new ChangeStateService(Git, ChangePlacer, FinishedChecker, FixState, Progress, SpecReader, ReviewReader, Apps));
        _staleChecker = new(() => new StaleChecker(Git, Resolver, ChangeLocator, Apps));
        _documentChecker = new(() => new DocumentCheckService(DocumentReader, Git, Git, Git, MarkerReader, CrossChecker));
        _committer = new(() => new Committer(Git, Resolver, ChangeLocator, Apps, DocumentChecker, Progress, ReviewReader, MarkerReader, ScopeRules));
        _changeRename = new(() => new ChangeRenameService(Git, Apps, BranchChecker, ChangeRecords));
        _changeRemove = new(() => new ChangeRemoveService(Git, Apps, ChangeRecords));

        _hookConfig = new(() => new HookConfigService(Git, Git));
        _ledger = new(() => new LedgerStore(Git, FileSystem));
        _hookScripts = new(() => new HookScriptExporter(Git, Git));
        _hookProcess = new(() => new HookProcessRunner(CommandRunner));
        _eventContext = new(() => new EventContextFactory(Git, Resolver, ChangeLocator, Apps));
        _baselineStore = new(() => new BaselineStore(Git));
        _baselineApprovals = new(() => new BaselineApprovals(Ledger, TimeProvider));
        _baselineTaker = new(() => new BaselineTaker(Git, BaselineStore, Apps, EventContext, HookScripts, HookProcess, TimeProvider));
        _redRecorder = new(() => new RedRecorder(Git, PlanReader, Apps, EventContext, Ledger, HookProcess, TimeProvider));
        _redVerdict = new(() => new RedVerdictService(Ledger, RedRecorder));

        _buildStartStep = new(() => new BuildStartStep(Git, Apps, EventContext, Ledger, BaselineTaker, BaselineApprovals, ChangeRecords, ScopeRules));
        _eventRunner = new(() => new EventRunner(
            Git,
            HookConfig,
            Ledger,
            HookScripts,
            HookProcess,
            [
                new ChangeStartStep(Git, Apps, BranchChecker, ChangeRecords),
                new DocAcceptStep(Git),
                BuildStartStep,
                new TaskDoneStep(),
                new BuildFinishStep(Git, Progress, Apps, EventContext, BaselineTaker, BaselineApprovals, ChangeRecords, ScopeRules),
                new ReviewFinishStep(),
                new ChangeDoneStep(Git, PullRequests, Progress, ReviewReader, Apps, ChangeRecords, ScopeRules),
            ],
            TimeProvider));
        _allowListedRunner = new(() => new AllowListedCommandRunner());
        _buildLogWriter = new(() => new BuildLogWriter(FileSystem));
        _workspaceLocator = new(() => new WorkspaceLocator(Resolver));
        _workflowEventBridge = new(() => new WorkflowEventBridge(EventContext, EventRunner, HookConfig, WorkspaceLocator, FileSystem));
        _taskRepoResolver = new(() => new TaskRepoResolver(WorkspaceLocator, Apps, Git, FileSystem, Ledger));
        _taskEvaluator = new(() => new TaskEvaluator(Git, Git, Git, Git, AllowListedRunner, BuildLogWriter, WorkflowEventBridge, TaskRepoResolver, TimeProvider));
        _checkRunner = new(() => new CheckRunner(Git, AllowListedRunner, WorkflowEventBridge, TaskRepoResolver, TimeProvider));
        _approvalRecorder = new(() => new ApprovalRecorder(TimeProvider));
        _publisher = new(() => new Publisher(Git, Git, Git, PullRequests, WorkflowEventBridge, TimeProvider));
        _documentCommitter = new(() => new DocumentCommitter(
            Git,
            Git,
            IntentReader,
            SpecReader,
            PlanReader,
            ReviewReader,
            FrontMatterEdit,
            CrossChecker,
            new PlanBaseCheck(TaskRepoResolver, Git, Git, Git, FileSystem),
            WorkflowEventBridge,
            FileSystem,
            TimeProvider));
        _workflowRunner = new(() => new WorkflowRunner(
            TaskEvaluator,
            CheckRunner,
            ApprovalRecorder,
            Publisher,
            DocumentCommitter));
        _workflowStateReader = new(() => new WorkflowStateReader(PlanReader, ReviewReader, ChangeState, TaskRepoResolver, WorkspaceLocator, FileSystem));
        _changeStarter = new(() => new ChangeStarter(WorkspaceLocator, MarkerReader, ChangeLocator, ChangeList, ScopeRules, EventRunner, Git, Git, Git, FileSystem, TimeProvider));
        _stepAdvancer = new(() => new StepAdvancer(TaskEvaluator, CheckRunner, Publisher, FileSystem, WorkflowStateReader, WorkflowEventBridge));
        _workSubmitter = new(() => new WorkSubmitter(DocumentCommitter, StepAdvancer));
        _taskRestarter = new(() => new TaskRestarter(TaskRepoResolver, Git, Git, TimeProvider));
        _taskOverrider = new(() => new TaskOverrider(Git, Git, Git, Git, BuildLogWriter, WorkflowEventBridge, TaskRepoResolver, TimeProvider));
        _changeAbandoner = new(() => new ChangeAbandoner(WorkspaceLocator, Git, ChangeLocator, ChangeRemove));
        _decisionApplier = new(() => new DecisionApplier(ApprovalRecorder, DocumentCommitter, TaskRestarter, TaskOverrider, ChangeAbandoner));
    }

    /// <summary>Creates the harness-neutral driver over this composition (see <see cref="IHoshinDriver"/>).</summary>
    public IHoshinDriver CreateDriver(HoshinDriverOptions options) =>
        new HoshinDriver(ChangeStarter, StepAdvancer, WorkSubmitter, DecisionApplier, Git, Ledger, FileSystem, options);
}
