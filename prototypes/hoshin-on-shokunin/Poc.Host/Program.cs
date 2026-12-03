using Poc.Steps;
using Shokunin.Host;
using WorkflowCore.Interface;

// Shokunin's own host, composed as Shokunin.Host's Program.cs does, on the FileSystem provider with loopback-only local auth.
var builder = WebApplication.CreateBuilder(args);

var root = builder.Configuration["Poc:StoreRoot"] ?? throw new InvalidOperationException("Poc:StoreRoot is not configured.");
var hoshinRoot = builder.Configuration["Poc:HoshinRoot"] ?? throw new InvalidOperationException("Poc:HoshinRoot is not configured.");
builder.Configuration["Security:Mode"] = "Local";
builder.Configuration["Security:LocalToken"] = builder.Configuration["POC_TOKEN"]
    ?? throw new InvalidOperationException("POC_TOKEN is not set.");
builder.Configuration["urls"] = builder.Configuration["Poc:Url"] ?? "http://127.0.0.1:5480";

var selection = new PersistenceSelection(PersistenceProvider.FileSystem, root, DatabaseName: null);
HostComposition.ConfigureServices(builder, selection);
builder.Services.AddPocSteps(new PocOptions(hoshinRoot));

var app = builder.Build();
await HostComposition.InitializeSchema(app, selection);

// Before start, as FileSystemHostTests does, so ActivityStartupRecovery can relaunch POC activities on boot.
app.Services.GetRequiredService<IWorkflowRegistry>().RegisterPocWorkflows();

HostComposition.ConfigurePipeline(app);
app.Run();
