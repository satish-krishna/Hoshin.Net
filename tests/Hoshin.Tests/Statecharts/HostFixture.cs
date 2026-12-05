using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Hoshin.Host;
using Microsoft.AspNetCore.Builder;
using Shokunin.Hosting;

namespace Hoshin.Tests.Statecharts;

/// <summary>
/// A running Hoshin sidecar on a real temporary store, in process (<see cref="Start"/>) or as a child process (<see cref="StartProcess"/>).
/// <see cref="Restart"/> reuses the same store and port.
/// </summary>
public sealed class HostFixture : IAsyncDisposable
{
    private readonly bool _ownsStore;
    private readonly Action<IShokuninBuilder>? _extra;
    private readonly bool _asProcess;
    private readonly HoshinHostOptions _options;
    private WebApplication? _app;
    private Process? _process;

    private HostFixture(HoshinHostOptions options, bool ownsStore, bool asProcess, Action<IShokuninBuilder>? extra)
    {
        _options = options;
        _ownsStore = ownsStore;
        _asProcess = asProcess;
        _extra = extra;
        Client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{options.Port}"), Timeout = TimeSpan.FromSeconds(60) };
        Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", options.Token);
    }

    /// <summary>A client that sends the host's token.</summary>
    public HttpClient Client { get; }

    public string StoreRoot => _options.StoreRoot;

    public int Port => _options.Port;

    public string Token => _options.Token;

    /// <summary>Starts the host in this process. <paramref name="extra"/> registers probe steps. A null store root uses a fresh temporary folder that is deleted on dispose.</summary>
    public static async Task<HostFixture> Start(string? storeRoot = null, Action<IShokuninBuilder>? extra = null)
    {
        var fixture = Create(storeRoot, asProcess: false, extra);
        return await fixture.LaunchOrDispose();
    }

    /// <summary>Starts <c>Hoshin.Host.dll</c> as a child process, for tests that kill the host.</summary>
    public static async Task<HostFixture> StartProcess(string? storeRoot = null)
    {
        var fixture = Create(storeRoot, asProcess: true, extra: null);
        return await fixture.LaunchOrDispose();
    }

    /// <summary>Stops the host and starts it again on the same store and port.</summary>
    public async Task Restart()
    {
        await Stop();
        await Launch();
    }

    /// <summary>Kills the child process tree with no graceful shutdown. Only valid for <see cref="StartProcess"/>.</summary>
    public async Task Kill()
    {
        if (_process is null)
        {
            throw new InvalidOperationException("Kill applies to a host started with StartProcess.");
        }

        var process = _process;
        _process = null;
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            await process.WaitForExitAsync();
        }
        catch (InvalidOperationException)
        {
            // The process exited between the check and the kill; nothing is left to stop.
        }
        finally
        {
            process.Dispose();
        }
    }

    public async Task<JsonObject> Entity(string id)
    {
        using var response = await Client.GetAsync($"/v1/entities/{Uri.EscapeDataString(id)}");
        var text = await response.Content.ReadAsStringAsync();
        return response.StatusCode == HttpStatusCode.OK
            ? JsonNode.Parse(text)!.AsObject()
            : throw new InvalidOperationException($"GET entity {id} -> {(int)response.StatusCode} {text}");
    }

    /// <summary>Submits a command, waits for its receipt to settle, and returns the wire status (applied, dropped_stale, dropped_unhandled, error, or pending if it did not settle in time).</summary>
    public async Task<string> Command(string entityId, string commandId, string evt, JsonObject payload)
    {
        var body = new JsonObject { ["commandId"] = commandId, ["event"] = evt, ["payload"] = payload }.ToJsonString();
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var posted = await Client.PostAsync($"/v1/entities/{Uri.EscapeDataString(entityId)}/commands", content);
        if (posted.StatusCode is not (HttpStatusCode.Accepted or HttpStatusCode.OK))
        {
            throw new InvalidOperationException($"Command {commandId} -> {(int)posted.StatusCode} {await posted.Content.ReadAsStringAsync()}");
        }

        var status = "pending";
        var until = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < until)
        {
            using var receipt = await Client.GetAsync($"/v1/commands/{Uri.EscapeDataString(commandId)}");
            if (receipt.StatusCode == HttpStatusCode.OK)
            {
                status = JsonNode.Parse(await receipt.Content.ReadAsStringAsync())?["status"]?.GetValue<string>() ?? status;
                if (status is "applied" or "dropped_stale" or "dropped_unhandled" or "error")
                {
                    return status;
                }
            }

            await Task.Delay(50);
        }

        return status;
    }

    /// <summary>Polls the entity until <paramref name="until"/> holds, and returns it. Throws on timeout.</summary>
    public async Task<JsonObject> WaitFor(string id, Func<JsonObject, bool> until, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        JsonObject? last = null;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                last = await Entity(id);
                if (until(last))
                {
                    return last;
                }
            }
            catch (InvalidOperationException)
            {
                // The entity may not exist yet; keep polling until the deadline.
            }

            await Task.Delay(50);
        }

        throw new TimeoutException($"Entity {id} did not reach the expected state within {timeout}. Last seen: {last?.ToJsonString()}");
    }

    /// <summary>Publishes a statechart definition. Its id is the chart's <c>entityType</c>.</summary>
    public async Task PublishDefinition(string json)
    {
        var id = JsonNode.Parse(json)!["entityType"]!.GetValue<string>();
        var body = new JsonObject { ["id"] = id, ["kind"] = "Statechart", ["text"] = json }.ToJsonString();
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await Client.PostAsync("/v1/definitions", content);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Publish {id} -> {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Stop();
        Client.Dispose();
        if (_ownsStore && Directory.Exists(StoreRoot))
        {
            try
            {
                Directory.Delete(StoreRoot, recursive: true);
            }
            catch (IOException)
            {
                // A killed child process can hold a file for a moment; a leftover temp folder is harmless.
            }
        }
    }

    private static HostFixture Create(string? storeRoot, bool asProcess, Action<IShokuninBuilder>? extra)
    {
        var owns = storeRoot is null;
        var root = storeRoot ?? Path.Combine(Path.GetTempPath(), "hoshin-host-" + Guid.NewGuid().ToString("N"));
        var options = new HoshinHostOptions(root, Guid.NewGuid().ToString("N"), FreePort());
        return new HostFixture(options, owns, asProcess, extra);
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    /// <summary>Launches, and on failure releases everything the half-started fixture holds before rethrowing, because the caller never receives it.</summary>
    private async Task<HostFixture> LaunchOrDispose()
    {
        try
        {
            await Launch();
            return this;
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
    }

    private async Task Launch()
    {
        if (_asProcess)
        {
            LaunchProcess();
        }
        else
        {
            _app = await HoshinHostFactory.Build(_options, _extra);
            await _app.StartAsync();
            return;
        }

        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < deadline)
        {
            if (_process!.HasExited)
            {
                throw new InvalidOperationException($"Hoshin.Host exited with code {_process.ExitCode} before it was ready.");
            }

            try
            {
                using var probe = await Client.GetAsync("/v1/entities?limit=1");
                if (probe.StatusCode == HttpStatusCode.OK)
                {
                    return;
                }
            }
            catch (HttpRequestException)
            {
                // Not listening yet.
            }

            await Task.Delay(100);
        }

        throw new TimeoutException("Hoshin.Host did not become ready within 60 seconds.");
    }

    private void LaunchProcess()
    {
        var hostDll = Path.Combine(AppContext.BaseDirectory, "Hoshin.Host.dll");
        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add(hostDll);
        start.Environment["Hoshin__StoreRoot"] = _options.StoreRoot;
        start.Environment["Hoshin__Port"] = _options.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment["HOSHIN_HOST_TOKEN"] = _options.Token;
        _process = Process.Start(start) ?? throw new InvalidOperationException("Could not start Hoshin.Host.dll.");
    }

    /// <summary>Starts the host again on the same store and port after <see cref="Stop"/>.</summary>
    public Task Resume() => Launch();

    /// <summary>Stops the host and leaves it stopped. <see cref="Resume"/> starts it again.</summary>
    public async Task Stop()
    {
        if (_app is not null)
        {
            var app = _app;
            _app = null;
            try
            {
                await app.StopAsync();
            }
            finally
            {
                await app.DisposeAsync();
            }
        }

        if (_process is not null)
        {
            await Kill();
        }
    }
}
