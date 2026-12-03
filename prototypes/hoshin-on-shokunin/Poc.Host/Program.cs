using Shokunin.Host;

var builder = WebApplication.CreateBuilder(args);
var root = builder.Configuration["Poc:StoreRoot"] ?? throw new InvalidOperationException("Poc:StoreRoot is not configured.");
builder.Configuration["Security:Mode"] = "Local";
builder.Configuration["urls"] ??= "http://127.0.0.1:5480";

var selection = new PersistenceSelection(PersistenceProvider.FileSystem, root, DatabaseName: null);
HostComposition.ConfigureServices(builder, selection);

var app = builder.Build();
await HostComposition.InitializeSchema(app, selection);
HostComposition.ConfigurePipeline(app);
app.Run();
