using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace Poc.Driver;

/// <summary>The four Shokunin endpoints the Workbench would use, plus definition and entity creation for <c>poc new</c>.</summary>
public sealed class Api : IDisposable
{
    private readonly HttpClient _http;

    public Api(string baseUrl, string token)
    {
        _http = new HttpClient { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromMinutes(5) };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    public async Task<(HttpStatusCode Status, JsonNode? Body)> Send(HttpMethod method, string path, string? jsonBody = null)
    {
        using var req = new HttpRequestMessage(method, path);
        if (jsonBody is not null) req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
        using var resp = await _http.SendAsync(req);
        var text = await resp.Content.ReadAsStringAsync();
        return (resp.StatusCode, string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text));
    }

    public async Task<JsonObject?> Entity(string id)
    {
        var (status, body) = await Send(HttpMethod.Get, $"/v1/entities/{Uri.EscapeDataString(id)}");
        return status == HttpStatusCode.OK ? body as JsonObject : null;
    }

    public async Task<List<JsonObject>> Entities(string type)
    {
        var all = new List<JsonObject>();
        string? cursor = null;
        do
        {
            var path = $"/v1/entities?type={type}&limit=200" + (cursor is null ? "" : $"&cursor={Uri.EscapeDataString(cursor)}");
            var (status, body) = await Send(HttpMethod.Get, path);
            if (status != HttpStatusCode.OK) throw new InvalidOperationException($"GET {path} -> {(int)status} {body}");
            all.AddRange(body!["items"]!.AsArray().Select(i => i!.AsObject()));
            cursor = body["nextCursor"]?.GetValue<string>();
        } while (cursor is not null);
        return all;
    }

    /// <summary>Submits a command and waits until its receipt settles. Returns the final status string.</summary>
    public async Task<string> SubmitAndSettle(string entityId, string rawBody, string commandId)
    {
        var (status, body) = await Send(HttpMethod.Post, $"/v1/entities/{Uri.EscapeDataString(entityId)}/commands", rawBody);
        if (status is not (HttpStatusCode.Accepted or HttpStatusCode.OK))
            throw new InvalidOperationException($"Command {commandId} -> {(int)status} {body}");
        for (var i = 0; i < 600; i++)
        {
            var (s, receipt) = await Send(HttpMethod.Get, $"/v1/commands/{Uri.EscapeDataString(commandId)}");
            var st = s == HttpStatusCode.OK ? receipt?["status"]?.GetValue<string>() : null;
            if (st is "applied" or "dropped_stale" or "dropped_unhandled" or "error") return st;
            await Task.Delay(500);
        }
        throw new TimeoutException($"Command {commandId} did not settle.");
    }

    public static string CommandBody(string commandId, string evt, JsonObject? payload) =>
        new JsonObject { ["commandId"] = commandId, ["event"] = evt, ["payload"] = payload }.ToJsonString();

    public void Dispose() => _http.Dispose();
}
