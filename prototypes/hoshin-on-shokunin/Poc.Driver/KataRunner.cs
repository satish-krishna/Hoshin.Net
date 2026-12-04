using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Poc.Driver;

/// <summary>Writes a run-spec for a requested run, runs <c>kata run</c>, relays questions to the console, and returns the outcome.</summary>
public sealed class KataRunner(string kataBin, string model, Action<string> say)
{
    /// <summary>
    /// The engineer's own plugins and instructions, switched off for every run so no Hoshin hook or guard (or any other personal plugin's
    /// session-start context) runs inside the prototype. Identities as Kata's run.given reported them on this machine.
    /// </summary>
    private static readonly string[] PersonalPlugins =
    [
        "hoshin@hoshin-net", "byom@byom", "yokoten@yokoten", "superpowers@claude-plugins-official", "claude-code-setup@claude-plugins-official",
        "claude-md-management@claude-plugins-official", "code-simplifier@claude-plugins-official", "feature-dev@claude-plugins-official",
        "frontend-design@claude-plugins-official", "hookify@claude-plugins-official", "playground@claude-plugins-official",
        "plugin-dev@claude-plugins-official", "skill-creator@claude-plugins-official", "supabase@claude-plugins-official",
    ];

    /// <summary>Static deny list for every step. Duplicates what kata-sdlc's permissions.rs owns in the real design; accepted for the prototype.</summary>
    private static readonly string[] AlwaysDeny =
    [
        "Bash(git push*)", "Bash(git -C* push*)", "Bash(gh *)", "Bash(git remote*)", "Bash(git commit*)", "Bash(* --no-verify*)",
        "Bash(git config*)",
    ];

    public static JsonObject Spec(string key, JsonObject run, string repo, string model)
    {
        var deny = new JsonArray(AlwaysDeny.Select(d => (JsonNode)JsonValue.Create(d)!).ToArray());
        if (Environment.GetEnvironmentVariable("POC_SKIP_PATH_DENY") != "1")
            foreach (var p in run["denyPaths"]?.AsArray() ?? [])
            {
                deny.Add($"Edit({p})");
                deny.Add($"Write({p})");
            }

        var interactive = run["interactive"]?.GetValue<bool>() == true;
        return new JsonObject
        {
            ["schema"] = 1,
            ["name"] = $"poc-{run["step"]}",
            ["description"] = key,
            ["task"] = run["brief"]!.GetValue<string>(),
            ["workdir"] = repo.Replace('\\', '/'),
            ["model"] = new JsonObject { ["id"] = model },
            ["leash"] = new JsonObject { ["timeout_secs"] = 3600, ["max_budget_usd"] = 10.0 },
            ["auth"] = new JsonObject { ["bare"] = false },
            ["interactive"] = new JsonObject { ["enabled"] = interactive },
            ["permissions"] = new JsonObject { ["mode"] = "auto", ["deny"] = deny },
            ["env"] = new JsonObject
            {
                ["GIT_CONFIG_COUNT"] = "1",
                ["GIT_CONFIG_KEY_0"] = "credential.helper",
                ["GIT_CONFIG_VALUE_0"] = "",
                ["GIT_SSH_COMMAND"] = "false",
            },
            ["given"] = new JsonObject
            {
                ["plugins"] = new JsonArray(PersonalPlugins.Select(p => (JsonNode)JsonValue.Create($"personal:plugin:{p}")!).ToArray()),
                ["instructions"] = new JsonArray(JsonValue.Create("personal:instruction:CLAUDE.md")),
            },
        };
    }

    public async Task<JsonObject> Run(string key, JsonObject run, string repo, string specDir, string logDir)
    {
        Directory.CreateDirectory(specDir);
        Directory.CreateDirectory(logDir);
        var specPath = Path.Combine(specDir, key + ".json");
        await File.WriteAllTextAsync(specPath, Spec(key, run, repo, model).ToJsonString(new() { WriteIndented = true }));

        var psi = new ProcessStartInfo(kataBin)
        {
            WorkingDirectory = repo,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add("run");
        psi.ArgumentList.Add(specPath);
        // Also on the kata process itself, as the hand-over asks; the run-spec's env carries them to the agent's shell.
        psi.Environment["GIT_CONFIG_COUNT"] = "1";
        psi.Environment["GIT_CONFIG_KEY_0"] = "credential.helper";
        psi.Environment["GIT_CONFIG_VALUE_0"] = "";
        psi.Environment["GIT_SSH_COMMAND"] = "false";

        var interactive = run["interactive"]?.GetValue<bool>() == true;
        var wall = Stopwatch.StartNew();
        using var p = Process.Start(psi)!;
        await using var events = new StreamWriter(Path.Combine(logDir, key + ".ndjson"));
        var stderrTask = p.StandardError.ReadToEndAsync();

        JsonObject? terminal = null, diff = null;
        int asked = 0;
        string? line;
        while ((line = await p.StandardOutput.ReadLineAsync()) is not null)
        {
            await events.WriteLineAsync(line);
            JsonObject e;
            try { e = JsonNode.Parse(line)!.AsObject(); } catch { say($"  ? {line}"); continue; }
            var type = e["type"]?.GetValue<string>();
            switch (type)
            {
                case "run.started": say($"  run started ({e["model"]})"); break;
                case "assistant.text": say($"  agent: {Short(e["text"]?.GetValue<string>(), 300)}"); break;
                case "tool.use": say($"  tool {e["name"]}: {Short(e["input_summary"]?.GetValue<string>(), 160)}"); break;
                case "tool.result" when e["ok"]?.GetValue<bool>() == false: say($"  tool {e["name"]} failed: {Short(e["summary"]?.GetValue<string>(), 200)}"); break;
                case "permission.decided" when e["allow"]?.GetValue<bool>() == false: say($"  denied {e["tool"]}: {Short(e["input_summary"]?.GetValue<string>(), 160)}"); break;
                case "ask.requested":
                    asked++;
                    var answer = interactive ? AskConsole(e) : AutoAnswer(e);
                    await p.StandardInput.WriteLineAsync($"answer {e["id"]} {answer.ToJsonString()}");
                    await p.StandardInput.FlushAsync();
                    break;
                case "ask.answered": say($"  answered: {e["answers"]?.ToJsonString()}"); break;
                case "permission.requested":
                    say($"  PERMISSION {e["tool"]}: {e["input_summary"]}  allow? [y/N]");
                    var yes = (Console.ReadLine() ?? "").Trim().StartsWith('y');
                    await p.StandardInput.WriteLineAsync($"decide {e["id"]} {(yes ? "allow" : "deny")}");
                    await p.StandardInput.FlushAsync();
                    break;
                case "run.diff": diff = e; break;
                case "run.completed" or "run.error" or "run.cancelled": terminal = e; break;
            }
        }
        await p.WaitForExitAsync();
        var stderr = await stderrTask;
        wall.Stop();

        return new JsonObject
        {
            ["key"] = key,
            ["step"] = run["step"]?.GetValue<string>(),
            ["exitCode"] = p.ExitCode,
            ["terminal"] = terminal?["type"]?.GetValue<string>() ?? "none",
            ["costUsd"] = terminal?["cost_usd"]?.DeepClone(),
            ["durationMs"] = terminal?["duration_ms"]?.DeepClone(),
            ["wallMs"] = wall.ElapsedMilliseconds,
            ["numTurns"] = terminal?["num_turns"]?.DeepClone(),
            ["questions"] = asked,
            ["result"] = Short(terminal?["result"]?.GetValue<string>() ?? terminal?["message"]?.GetValue<string>() ?? Short(stderr, 500), 2000),
            ["diff"] = diff is null ? null : new JsonObject
            {
                ["files"] = diff["files"]?.AsArray().Count ?? 0,
                ["insertions"] = diff["insertions"]?.DeepClone(),
                ["deletions"] = diff["deletions"]?.DeepClone(),
            },
        };
    }

    private JsonArray AskConsole(JsonObject e)
    {
        // POC_ANSWER_INBOX: the questions are also written to <inbox>/<id>.question.json and the answer is read from
        // <inbox>/<id>.answer.txt (one line per question), so the engineer can answer a driver running in the background.
        if (Environment.GetEnvironmentVariable("POC_ANSWER_INBOX") is { Length: > 0 } inbox)
        {
            Directory.CreateDirectory(inbox);
            var id = e["id"]!.GetValue<string>();
            File.WriteAllText(Path.Combine(inbox, id + ".question.json"), e.ToJsonString(new() { WriteIndented = true }));
            foreach (var q in e["questions"]!.AsArray())
                say($"  QUESTION [{q!["kind"]}] {q["header"]}: {q["question"]} options={q["options"]?.ToJsonString()}");
            say($"  waiting for {Path.Combine(inbox, id + ".answer.txt")}");
            var answerFile = Path.Combine(inbox, id + ".answer.txt");
            while (!File.Exists(answerFile)) Thread.Sleep(1000);
            Thread.Sleep(300);
            var lines = File.ReadAllLines(answerFile);
            var fromFile = new JsonArray();
            var qs = e["questions"]!.AsArray();
            for (var i = 0; i < qs.Count; i++)
            {
                var raw = i < lines.Length ? lines[i].Trim() : "";
                var options = qs[i]!["options"]?.AsArray() ?? [];
                var chosen = int.TryParse(raw, out var k) && k >= 1 && k <= options.Count ? options[k - 1]!["label"]!.GetValue<string>() : raw;
                say($"  -> {chosen}");
                fromFile.Add(new JsonArray(JsonValue.Create(chosen)));
            }
            return fromFile;
        }

        var answers = new JsonArray();
        foreach (var q in e["questions"]!.AsArray())
        {
            say("");
            say($"  QUESTION [{q!["kind"]}] {q["header"]}: {q["question"]}");
            var options = q["options"]?.AsArray() ?? [];
            for (var i = 0; i < options.Count; i++)
                say($"    {i + 1}. {options[i]!["label"]}{(options[i]!["description"] is { } d ? " - " + d : "")}");
            say("  answer (an option number, or text): ");
            var raw = (Console.ReadLine() ?? "").Trim();
            var chosen = int.TryParse(raw, out var n) && n >= 1 && n <= options.Count ? options[n - 1]!["label"]!.GetValue<string>() : raw;
            say($"  -> {chosen}");
            answers.Add(new JsonArray(JsonValue.Create(chosen)));
        }
        return answers;
    }

    private JsonArray AutoAnswer(JsonObject e)
    {
        say($"  question on a non-interactive run, answered automatically: {e["questions"]?.ToJsonString()}");
        var answers = new JsonArray();
        foreach (var _ in e["questions"]!.AsArray()) answers.Add(new JsonArray(JsonValue.Create("Decide yourself and record the decision in your final reply.")));
        return answers;
    }

    private static string Short(string? s, int n) =>
        s is null ? "" : (s.Length <= n ? s : s[..n] + "...").Replace("\r", "").Replace("\n", " | ");
}
