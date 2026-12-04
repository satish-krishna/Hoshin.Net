using Hoshin.Host;

var settings = new ConfigurationBuilder().AddEnvironmentVariables().AddCommandLine(args).Build();
var storeRoot = settings["Hoshin:StoreRoot"];
var token = Environment.GetEnvironmentVariable("HOSHIN_HOST_TOKEN");
if (string.IsNullOrWhiteSpace(storeRoot) || string.IsNullOrWhiteSpace(token) || !int.TryParse(settings["Hoshin:Port"], out var port))
{
    await Console.Error.WriteLineAsync("Hoshin.Host needs Hoshin:StoreRoot, Hoshin:Port and the HOSHIN_HOST_TOKEN environment variable.");
    return 2;
}

var app = await HoshinHostFactory.Build(new HoshinHostOptions(storeRoot, token, port));
await app.RunAsync();
return 0;
