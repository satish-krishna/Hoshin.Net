using Hoshin.Workflows;
using Shokunin.Auth.LocalToken;
using Shokunin.Hosting;
using Shokunin.Hosting.AspNetCore;
using Shokunin.Hosting.Persistence.FileSystem;

namespace Hoshin.Host;

/// <summary>Composes the Hoshin sidecar: Shokunin's web host on the FileSystem store with loopback token auth.</summary>
public static class HoshinHostFactory
{
    /// <summary>Actor recorded for commands that arrive through the local token.</summary>
    public const string WorkbenchActor = "user:workbench";

    /// <summary>
    /// Builds the host and initializes the store schema. The caller starts it. <paramref name="extra"/> runs last, so tests can register probe steps.
    /// </summary>
    public static async Task<WebApplication> Build(HoshinHostOptions options, Action<IShokuninBuilder>? extra = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls($"http://127.0.0.1:{options.Port}");
        builder.AddShokuninWeb(shokunin =>
        {
            shokunin
                .UseFileSystemPersistence(options.StoreRoot)
                .UseLocalTokenAuth(options.Token, actor: WorkbenchActor)
                .AddHoshinWorkflows();
            extra?.Invoke(shokunin);
        });

        var app = builder.Build();
        await app.InitializeShokuninSchemaAsync();
        app.UseShokuninHost();
        return app;
    }
}
