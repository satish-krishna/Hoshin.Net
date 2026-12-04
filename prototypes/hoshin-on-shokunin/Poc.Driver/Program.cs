using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Poc.Driver;

// Stand-in for the Kata Workbench: talks HTTP to Poc.Host and runs the kata binary. Configuration comes from the environment:
// POC_URL, POC_TOKEN, POC_WORKSPACE (holds .poc/), POC_DEFINITIONS (folder of *.statechart.json), POC_KATA (kata binary), POC_MODEL.
var url = Env("POC_URL", "http://127.0.0.1:5480");
var token = Env("POC_TOKEN");
var workspace = Path.GetFullPath(Env("POC_WORKSPACE"));
var pocDir = Path.Combine(workspace, ".poc");
var outcomes = Path.Combine(pocDir, "outcomes");
var delivered = Path.Combine(outcomes, "delivered");
Directory.CreateDirectory(delivered);

using var api = new Api(url, token);
var log = (string s) => Console.WriteLine($"{DateTime.Now:HH:mm:ss} {s}");

if (args.Length == 0) return Usage();
switch (args[0])
{
    case "new": return await New(args);
    case "accept": return await Decide(args, "draft.accepted", null);
    case "revise": return await Decide(args, "draft.revise", new JsonObject { ["reviseNote"] = Opt(args, "--note") ?? "" });
    case "retry": return await Decide(args, "retry", null);
    case "status": return await Status(args);
    case "run": return await RunLoop(args);
    default: return Usage();
}

int Usage()
{
    Console.Error.WriteLine("""
        poc new <change> --repo <path> --request <text> [--base main] [--max-attempts 3] [--force-test-edit]
        poc accept <change> | poc revise <change> --note <text> | poc retry <change>
        poc status [<change>]
        poc run [--until <change>=<state>[|<state>]]...
        """);
    return 2;
}

async Task<int> New(string[] a)
{
    var change = a[1].ToLowerInvariant();
    var repo = Path.GetFullPath(Opt(a, "--repo") ?? throw new ArgumentException("--repo is required"));
    var request = Opt(a, "--request") ?? throw new ArgumentException("--request is required");
    var baseBranch = Opt(a, "--base") ?? "main";
    var branch = $"change/{change}";

    foreach (var file in Directory.GetFiles(Env("POC_DEFINITIONS"), "*.statechart.json"))
    {
        var id = Path.GetFileName(file).Replace(".statechart.json", "");
        var (status, _) = await api.Send(HttpMethod.Get, $"/v1/definitions/{id}");
        if (status == HttpStatusCode.OK) continue;
        var body = new JsonObject { ["id"] = id, ["kind"] = "Statechart", ["text"] = await File.ReadAllTextAsync(file) };
        var (ps, pb) = await api.Send(HttpMethod.Post, "/v1/definitions", body.ToJsonString());
        log($"publish {id}: {(int)ps}{(ps == HttpStatusCode.Created ? "" : " " + pb)}");
    }

    var git = Run("git", "-C", repo, "branch", branch, baseBranch);
    log(git == 0 ? $"created branch {branch} from {baseBranch}" : $"branch {branch} not created (exists?)");

    var repoEntity = RepoEntityId(repo);
    if (await api.Entity(repoEntity) is null)
    {
        var (rs, rb) = await api.Send(HttpMethod.Post, "/v1/entities", new JsonObject
        {
            ["id"] = repoEntity, ["definitionId"] = "poc-repo",
            ["data"] = new JsonObject { ["path"] = repo, ["queue"] = new JsonArray() },
        }.ToJsonString());
        log($"repository entity {repoEntity}: {(int)rs}{(rs == HttpStatusCode.Created ? "" : " " + rb)}");
    }

    var (cs, cb) = await api.Send(HttpMethod.Post, "/v1/entities", new JsonObject
    {
        ["id"] = change, ["definitionId"] = "poc-change",
        ["data"] = new JsonObject
        {
            ["repo"] = repo, ["repoEntity"] = repoEntity, ["branch"] = branch, ["base"] = baseBranch, ["request"] = request,
            ["taskIndex"] = 0, ["attempt"] = 0, ["maxAttempts"] = int.Parse(Opt(a, "--max-attempts") ?? "3"),
            ["forceTestEdit"] = a.Contains("--force-test-edit"),
        },
    }.ToJsonString());
    log($"change entity {change}: {(int)cs}{(cs == HttpStatusCode.Created ? "" : " " + cb)}");
    if (cs != HttpStatusCode.Created) return 1;

    var st = await api.SubmitAndSettle(change, Api.CommandBody($"start-{change}", "start", null), $"start-{change}");
    log($"start: {st}");
    return 0;
}

async Task<int> Decide(string[] a, string evt, JsonObject? payload)
{
    var change = a[1].ToLowerInvariant();
    var entity = await api.Entity(change) ?? throw new InvalidOperationException($"No change {change}.");
    var id = $"{evt.Replace('.', '-')}-{change}-{entity["seq"]}";
    var st = await api.SubmitAndSettle(change, Api.CommandBody(id, evt, payload), id);
    log($"{evt} on {change} (in {entity["state"]}): {st}");
    return st == "applied" ? 0 : 1;
}

async Task<int> Status(string[] a)
{
    var ids = a.Length > 1 ? [a[1]] : (await api.Entities("poc-change")).Concat(await api.Entities("poc-repo")).Select(e => e["id"]!.GetValue<string>()).ToList();
    foreach (var id in ids)
    {
        var e = await api.Entity(id);
        if (e is null) { log($"{id}: not found"); continue; }
        var d = e["data"]!;
        var extra = e["entityType"]!.GetValue<string>() == "poc-repo"
            ? $"holder={d["holder"]} queue={d["queue"]?.ToJsonString()}"
            : $"task={d["taskIndex"]}/{d["taskCount"]} attempt={d["attempt"]} lastError={Trunc(d["lastError"]?.ToString(), 200)}";
        log($"{id}: {e["state"]} ({e["status"]}, seq {e["seq"]}) {extra}");
    }
    return 0;
}

async Task<int> RunLoop(string[] a)
{
    var until = new Dictionary<string, HashSet<string>>();
    for (var i = 1; i < a.Length - 1; i++)
        if (a[i] == "--until")
        {
            var parts = a[i + 1].Split('=', 2);
            until[parts[0].ToLowerInvariant()] = parts[1].Split('|').ToHashSet();
        }

    var runner = new KataRunner(KataBin(), Env("POC_MODEL", "sonnet"), log);

    // Redeliver every outcome that was written but not acknowledged, byte for byte as first sent.
    foreach (var file in Directory.GetFiles(outcomes, "*.json").OrderBy(f => File.GetCreationTimeUtc(f)))
    {
        var o = JsonNode.Parse(await File.ReadAllTextAsync(file))!.AsObject();
        var (entityId, commandId, body) = (o["entityId"]!.GetValue<string>(), o["commandId"]!.GetValue<string>(), o["body"]!.GetValue<string>());
        log($"redelivering undelivered outcome {commandId}");
        await Deliver(entityId, body, commandId, file, step: null);
    }

    while (true)
    {
        List<JsonObject> changes;
        try { changes = await api.Entities("poc-change"); }
        catch (HttpRequestException ex)
        {
            log($"host unreachable ({ex.Message}); retrying in 2 s");
            await Task.Delay(2000);
            continue;
        }
        if (until.Count > 0 && until.All(u => changes.Any(c => c["id"]!.GetValue<string>() == u.Key && u.Value.Contains(c["state"]!.GetValue<string>()))))
        {
            log("all --until conditions met");
            return 0;
        }

        JsonObject? pending = null;
        foreach (var summary in changes.Where(c => c["state"]!.GetValue<string>().EndsWith("Running", StringComparison.Ordinal)))
        {
            JsonObject? e;
            try { e = await api.Entity(summary["id"]!.GetValue<string>()); }
            catch (HttpRequestException) { break; }
            var run = e?["data"]?["run"] as JsonObject;
            var key = run?["key"]?.GetValue<string>();
            if (key is null || run!["outcomeReceived"]?.GetValue<bool>() == true) continue;
            if (File.Exists(Path.Combine(delivered, key + ".json")) || File.Exists(Path.Combine(outcomes, key + ".json"))) continue;
            pending = e;
            break;
        }

        if (pending is null) { await Task.Delay(2000); continue; }

        var changeId = pending["id"]!.GetValue<string>();
        var runObj = pending["data"]!["run"]!.AsObject();
        var runKey = runObj["key"]!.GetValue<string>();
        log($"== {changeId}: {pending["state"]} -> kata run {runKey}");
        var outcome = await runner.Run(runKey, runObj, pending["data"]!["repo"]!.GetValue<string>(),
            Path.Combine(pocDir, "specs"), Path.Combine(pocDir, "events"));
        log($"== {runKey} ended: exit {outcome["exitCode"]}, {outcome["terminal"]}, ${outcome["costUsd"]}, {outcome["durationMs"]} ms, {outcome["numTurns"]} turns");
        await File.AppendAllTextAsync(Path.Combine(pocDir, "metrics.ndjson"), outcome.ToJsonString() + "\n");

        var payload = new JsonObject { ["kata"] = outcome, ["run"] = new JsonObject { ["outcomeReceived"] = true } };
        var body = Api.CommandBody(runKey, "kata.done", payload);
        var file = Path.Combine(outcomes, runKey + ".json");
        await File.WriteAllTextAsync(file + ".tmp", new JsonObject { ["entityId"] = changeId, ["commandId"] = runKey, ["body"] = body }.ToJsonString());
        File.Move(file + ".tmp", file, overwrite: true);

        if (Environment.GetEnvironmentVariable("POC_CRASH_AFTER_RUN") is { Length: > 0 } crashStep
            && runObj["step"]?.GetValue<string>() == crashStep)
        {
            log($"POC_CRASH_AFTER_RUN={crashStep}: exiting before kata.done is submitted (simulated driver crash)");
            Environment.Exit(99);
        }

        await Deliver(changeId, body, runKey, file, runObj["step"]?.GetValue<string>());
    }
}

// Submits kata.done until its receipt settles, then marks the outcome delivered. A host that is down is retried: the outcome is on disk,
// so a retry is the same byte-for-byte redelivery a driver restart would do.
async Task Deliver(string changeId, string body, string commandId, string file, string? step)
{
    while (true)
    {
        try
        {
            var crashAfterSubmit = Environment.GetEnvironmentVariable("POC_CRASH_AFTER_SUBMIT") is { Length: > 0 } s && s == step;
            if (crashAfterSubmit)
            {
                var (code, _) = await api.Send(HttpMethod.Post, $"/v1/entities/{Uri.EscapeDataString(changeId)}/commands", body);
                log($"POC_CRASH_AFTER_SUBMIT={step}: kata.done submitted ({(int)code}); exiting before it is marked delivered (simulated driver crash)");
                Environment.Exit(98);
            }
            var status = await api.SubmitAndSettle(changeId, body, commandId);
            log($"kata.done {commandId}: {status}");
            File.Move(file, Path.Combine(delivered, Path.GetFileName(file)), overwrite: true);
            return;
        }
        catch (HttpRequestException ex)
        {
            log($"host unreachable delivering {commandId} ({ex.Message}); retrying in 2 s");
            await Task.Delay(2000);
        }
    }
}

string KataBin()
{
    if (Environment.GetEnvironmentVariable("POC_KATA") is { Length: > 0 } k) return k;
    for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
    {
        var candidate = Path.Combine(dir.FullName, "kata", "target", "release", OperatingSystem.IsWindows() ? "kata.exe" : "kata");
        if (File.Exists(candidate)) return candidate;
    }
    return "kata";
}

static string RepoEntityId(string repoPath)
{
    // Must match Poc.Steps.Holding.RepoEntityId.
    var full = Path.GetFullPath(repoPath).TrimEnd('\\', '/').ToLowerInvariant();
    return "repo-" + new string(full.Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
}

static int Run(string file, params string[] args)
{
    var psi = new ProcessStartInfo(file) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
    foreach (var x in args) psi.ArgumentList.Add(x);
    using var p = Process.Start(psi)!;
    p.WaitForExit();
    return p.ExitCode;
}

static string Env(string name, string? fallback = null) =>
    Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : fallback ?? throw new InvalidOperationException($"{name} is not set.");

static string? Opt(string[] a, string name)
{
    var i = Array.IndexOf(a, name);
    return i >= 0 && i + 1 < a.Length ? a[i + 1] : null;
}

static string? Trunc(string? s, int n) => s is null ? null : s.Length <= n ? s.Replace("\n", " | ") : s[..n].Replace("\n", " | ") + "...";
