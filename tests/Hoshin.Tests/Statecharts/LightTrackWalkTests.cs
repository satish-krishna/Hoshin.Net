using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Hoshin.Tests.Unit;
using Hoshin.Workflows.Definitions;
using Xunit;

namespace Hoshin.Tests.Statecharts;

/// <summary>
/// One change walked from draft to done through the real host, charts, steps and contract, with a scripted Workbench in place of Kata:
/// the plan's tasks are real red-green tasks on a tiny xUnit product, so the Red and Green judges and publish run real <c>dotnet test</c>.
/// </summary>
public sealed class LightTrackWalkTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(120);

    private static string State(JsonObject e) => e["state"]!.GetValue<string>();

    private static string? RunKey(JsonObject e) => e["data"]?["run"]?["key"]?.GetValue<string>();

    private static async Task Create(HostFixture host, WalkChange change)
    {
        var body = new JsonObject { ["id"] = change.Name, ["definitionId"] = "hoshin-light", ["data"] = change.Data() }.ToJsonString();
        using var created = await host.Client.PostAsync("/v1/entities", new StringContent(body, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal("applied", await host.Command(change.Name, "start-" + change.Name, "start", new JsonObject()));
    }

    private static async Task Accept(HostFixture host, WalkChange change) =>
        Assert.Equal("applied", await host.Command(change.Name, "accept-" + change.Name, "draft.accepted", change.Accepted()));

    private static string[] Subjects(string repo, string range) =>
        [.. TestGitFixture.Git(repo, "log", "--reverse", "--format=%s", range).Split('\n', StringSplitOptions.RemoveEmptyEntries)];

    private static async Task<PendingRun> WaitPending(ScriptedWorkbench bench, string id, string state)
    {
        var until = DateTime.UtcNow + Wait;
        while (DateTime.UtcNow < until)
        {
            if ((await bench.Pending()).FirstOrDefault(p => p.EntityId == id && p.State == state) is { } found)
            {
                return found;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException($"No pending {state} run for {id}.");
    }

    private static async Task<int> CommandHttpStatus(HostFixture host, string commandId)
    {
        using var receipt = await host.Client.GetAsync($"/v1/commands/{commandId}");
        return (int)receipt.StatusCode;
    }

    private static async Task<int> TransitionsInto(HostFixture host, string id, string state)
    {
        using var response = await host.Client.GetAsync($"/v1/entities/{id}/transitions");
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, text);
        return JsonNode.Parse(text)!.AsArray().Count(t => t!["to"]!.GetValue<string>() == state);
    }

    /// <summary>The chart with the write-tests deadline cut to 12 seconds, published as a newer version of hoshin-light before any entity is created.</summary>
    private static async Task PublishShortDeadline(HostFixture host)
    {
        var chart = JsonNode.Parse(TrackDefinitions.All.Single(d => d.EntityType == "hoshin-light").Json)!;
        chart["states"]!["writeTests"]!["deadline"]!["after"] = "00:00:12";
        await host.PublishDefinition(chart.ToJsonString());
    }

    /// <summary>Walks the change to its first write-tests request, which is pending, and returns it.</summary>
    private static async Task<PendingRun> ToWriteTests(WalkEnvironment env, ScriptedWorkbench bench, WalkChange change)
    {
        await Create(env.Host, change);
        await bench.Serve(change.Name, e => State(e) == "draftDecision");
        await Accept(env.Host, change);
        return await WaitPending(bench, change.Name, "writeTests");
    }

    [Fact]
    public async Task Two_task_fix_reaches_done_with_the_expected_commits()
    {
        using var world = new WalkWorld();
        var change = world.Change("greeting");
        await using var env = await WalkEnvironment.Start();
        var bench = new ScriptedWorkbench(env.Host);
        bench.Register(change);

        await Create(env.Host, change);
        await bench.Serve("greeting", e => State(e) == "draftDecision");
        await Accept(env.Host, change);
        var done = await bench.Serve("greeting", e => State(e) == "done" && e["status"]!.GetValue<string>() == "Completed");

        Assert.Equal("Completed", done["status"]!.GetValue<string>());
        Assert.Equal(
            [
                "test(T1): add failing tests",
                "fix(T1): Greet",
                "test(T2): add failing tests",
                "fix(T2): Farewell",
            ],
            Subjects(world.Product, "main..fix/greeting"));
        Assert.Equal(
            ["docs(greeting): draft intent, spec and plan", "docs(greeting): review 1"],
            Subjects(world.Master, "main..docs/greeting"));
        Assert.Equal(["https://example.test/pr/1", "https://example.test/pr/2"], [done["data"]!["prUrl"]!.GetValue<string>(), done["data"]!["masterPrUrl"]!.GetValue<string>()]);
        Assert.Equal([world.Product, world.Master], env.PullRequests.Opened.Select(o => o.Repo));
        Assert.Equal(
            TestGitFixture.Git(world.Product, "rev-parse", "fix/greeting"),
            TestGitFixture.Git(world.Product + ".remote.git", "rev-parse", "refs/heads/fix/greeting"));
        Assert.Equal(
            TestGitFixture.Git(world.Master, "rev-parse", "docs/greeting"),
            TestGitFixture.Git(world.Master + ".remote.git", "rev-parse", "refs/heads/docs/greeting"));
        Assert.Empty(await bench.Pending());
        var repo = await env.Host.WaitFor(change.RepoEntity, e => State(e) == "free", Wait);
        Assert.Equal("free", State(repo));
    }

    [Fact]
    public async Task A_publish_failure_is_retried_with_build_and_reaches_done()
    {
        using var world = new WalkWorld();
        var change = world.Change("retry", tasks: 1);
        await using var env = await WalkEnvironment.Start();
        var host = env.Host;
        var bench = new ScriptedWorkbench(host);
        bench.Register(change);
        env.PullRequests.SignInFailure = "gh is not signed in";
        await Create(host, change);
        await bench.Serve("retry", e => State(e) == "draftDecision");
        await Accept(host, change);

        var stopped = await bench.Serve("retry", e => State(e) == "stopped");

        Assert.Contains("not signed in", stopped["data"]!["lastError"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Empty(env.PullRequests.Opened);
        env.PullRequests.SignInFailure = null;
        Assert.Equal("applied", await host.Command("retry", "build-retry", "build", new JsonObject()));
        var done = await bench.Serve("retry", e => State(e) == "done" && e["status"]!.GetValue<string>() == "Completed");

        Assert.Equal("Completed", done["status"]!.GetValue<string>());
        Assert.Equal(["test(T1): add failing tests", "fix(T1): Greet"], Subjects(world.Product, "main..fix/retry"));
        Assert.Equal(2, env.PullRequests.Opened.Count);
        Assert.Equal(0, await TransitionsInto(host, "retry", "buildStuck"));
        Assert.Equal(2, await TransitionsInto(host, "retry", "review"));
        Assert.Equal("free", State(await host.WaitFor(change.RepoEntity, e => State(e) == "free", Wait)));
    }

    [Fact]
    public async Task Hand_edit_after_accept_returns_to_draftDecision()
    {
        using var world = new WalkWorld();
        var change = world.Change("handedit");
        await using var env = await WalkEnvironment.Start();
        var bench = new ScriptedWorkbench(env.Host);
        bench.Register(change);
        await ToWriteTests(env, bench, change);

        change.EditPlanByHand();
        var back = await bench.Serve("handedit", e => State(e) == "draftDecision");

        Assert.Equal("draftDecision", State(back));
        Assert.Empty(await bench.Pending());
        Assert.Empty(Subjects(world.Product, "main..fix/handedit"));
        await env.Host.WaitFor(change.RepoEntity, e => State(e) == "free", Wait);
    }

    [Fact]
    public async Task Duplicate_and_stale_kata_done_move_the_change_once()
    {
        using var world = new WalkWorld();
        var change = world.Change("dup", tasks: 1);
        await using var env = await WalkEnvironment.Start();
        var host = env.Host;
        var bench = new ScriptedWorkbench(host);
        bench.Register(change);
        await Create(host, change);

        var first = await WaitPending(bench, "dup", "draft");
        Assert.True(bench.Start(first));
        var payload = new JsonObject { ["kata"] = JsonNode.Parse(File.ReadAllText(bench.OutcomePath(first.Run.Key, change))) };
        Assert.Equal("applied", await bench.Post("dup", first.Run.Key));
        var replay = await host.Command("dup", first.Run.Key, "kata.done", payload.DeepClone().AsObject());
        var duplicate = await host.Command("dup", first.Run.Key + "-again", "kata.done", payload.DeepClone().AsObject());
        await host.WaitFor("dup", e => State(e) == "draftDecision", Wait);

        Assert.Equal("applied", replay);
        Assert.StartsWith("dropped", duplicate, StringComparison.Ordinal);
        Assert.Equal(1, await TransitionsInto(host, "dup", "judgeDraft"));

        Assert.Equal("applied", await host.Command("dup", "revise-dup", "draft.revise", new JsonObject { ["reviseNote"] = "Once more." }));
        var second = await WaitPending(bench, "dup", "draft");
        Assert.NotEqual(first.Run.Key, second.Run.Key);
        var stale = await host.Command("dup", first.Run.Key + "-late", "kata.done", payload.DeepClone().AsObject());
        var still = await host.Entity("dup");

        Assert.StartsWith("dropped", stale, StringComparison.Ordinal);
        Assert.Equal("draft", State(still));
        Assert.Equal(second.Run.Key, RunKey(still));
        Assert.Equal(1, await TransitionsInto(host, "dup", "judgeDraft"));

        await bench.Serve("dup", e => State(e) == "draftDecision" && e["data"]!["judgedKey"]?.GetValue<string>() == second.Run.Key);
        Assert.Equal(2, await TransitionsInto(host, "dup", "judgeDraft"));
    }

    [Fact]
    public async Task Kept_outcome_for_a_timed_out_run_is_not_reposted_after_retry()
    {
        using var world = new WalkWorld();
        var change = world.Change("kept", tasks: 1);
        await using var env = await WalkEnvironment.Start();
        var host = env.Host;
        await PublishShortDeadline(host);
        var bench = new ScriptedWorkbench(host);
        bench.Register(change);
        var k1 = (await ToWriteTests(env, bench, change)).Run.Key;

        // The Workbench ran k1 and kept its outcome, but closed before it posted. The request times out.
        Assert.True(bench.Start(await WaitPending(bench, "kept", "writeTests")));
        await host.WaitFor("kept", e => State(e) == "buildStuck", Wait);

        // On restart the Workbench finds the entity not settled in writeTests: it marks k1 delivered without posting it.
        Assert.False(await bench.ReplayKept("kept", k1));
        Assert.True(bench.IsDelivered(k1));
        Assert.Equal("applied", await host.Command("kept", "retry-kept", "task.restarted", new JsonObject()));
        var judged = await bench.Serve("kept", e => State(e) == "implement");

        var k2 = judged["data"]!["judgedKey"]!.GetValue<string>();
        Assert.NotEqual(k1, k2);
        Assert.Equal(404, await CommandHttpStatus(host, k1));
        Assert.Equal(["test(T1): add failing tests"], Subjects(world.Product, "main..fix/kept"));
    }

    [Fact]
    public async Task A_timed_out_runs_kata_done_posted_into_the_retry_is_dropped_and_the_retrys_run_is_judged()
    {
        // The window: the retry is re-entering writeTests and its request is not written yet, so run.key is still k1.
        // k1's kata.done is held while task-start runs. Task-start retires k1 as judged, so the guard refuses it when it replays (ruling 33a).
        using var world = new WalkWorld();
        var change = world.Change("race", tasks: 1);
        await using var env = await WalkEnvironment.Start();
        var host = env.Host;
        await PublishShortDeadline(host);
        var bench = new ScriptedWorkbench(host);
        bench.Register(change);
        var k1 = (await ToWriteTests(env, bench, change)).Run.Key;
        Assert.True(bench.Start(await WaitPending(bench, "race", "writeTests")));
        await host.WaitFor("race", e => State(e) == "buildStuck", Wait);

        env.Gate.Arm();
        Assert.Equal("applied", await host.Command("race", "retry-race", "task.restarted", new JsonObject()));
        env.Gate.WaitBlocked(TimeSpan.FromSeconds(30));
        var body = new JsonObject
        {
            ["commandId"] = k1,
            ["event"] = "kata.done",
            ["payload"] = new JsonObject { ["kata"] = JsonNode.Parse(File.ReadAllText(bench.OutcomePath(k1, change))) },
        }.ToJsonString();
        using var posted = await host.Client.PostAsync("/v1/entities/race/commands", new StringContent(body, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Accepted, posted.StatusCode);
        env.Gate.Release();

        var k1Status = "pending";
        for (var until = DateTime.UtcNow + Wait; DateTime.UtcNow < until && k1Status == "pending"; await Task.Delay(50))
        {
            using var receipt = await host.Client.GetAsync($"/v1/commands/{k1}");
            k1Status = JsonNode.Parse(await receipt.Content.ReadAsStringAsync())?["status"]?.GetValue<string>() ?? k1Status;
        }

        Assert.StartsWith("dropped", k1Status, StringComparison.Ordinal);
        var retry = await WaitPending(bench, "race", "writeTests");
        Assert.NotEqual(k1, retry.Run.Key);
        var judged = await bench.Serve("race", e => State(e) == "implement");
        Assert.Equal(retry.Run.Key, judged["data"]!["judgedKey"]!.GetValue<string>());
    }

    [Fact]
    public async Task Host_restart_while_waiting_on_a_run_keeps_the_request()
    {
        using var world = new WalkWorld();
        var change = world.Change("restart", tasks: 1);
        await using var env = await WalkEnvironment.Start();
        var bench = new ScriptedWorkbench(env.Host);
        bench.Register(change);
        var before = await ToWriteTests(env, bench, change);

        await env.Host.Restart();

        var after = await WaitPending(bench, "restart", "writeTests");
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(before.Run, Hoshin.Workflows.Contracts.RunContract.Json), System.Text.Json.JsonSerializer.Serialize(after.Run, Hoshin.Workflows.Contracts.RunContract.Json));
        var done = await bench.Serve("restart", e => State(e) == "done" && e["status"]!.GetValue<string>() == "Completed");
        Assert.Equal("Completed", done["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task Host_killed_mid_judge_commits_once()
    {
        using var world = new WalkWorld();
        var change = world.Change("killed", tasks: 1, sleepMs: 3000);
        await using var host = await HostFixture.StartProcess(world.StoreRoot);
        var bench = new ScriptedWorkbench(host);
        bench.Register(change);
        await Create(host, change);
        await bench.Serve("killed", e => State(e) == "draftDecision");
        await Accept(host, change);
        await bench.Serve("killed", e => State(e) == "implement");

        // The implement run is posted: judge-green starts a test run that sleeps 3 s, and the host dies one second in, before it can commit.
        var implement = await WaitPending(bench, "killed", "implement");
        Assert.True(bench.Start(implement));
        Assert.Equal("applied", await bench.Post("killed", implement.Run.Key));
        await Task.Delay(TimeSpan.FromSeconds(1));
        await host.Kill();
        Assert.Equal(["test(T1): add failing tests"], Subjects(world.Product, "main..fix/killed"));

        await host.Resume();
        var review = await host.WaitFor("killed", e => State(e) == "review", Wait);

        Assert.Equal(implement.Run.Key, review["data"]!["judgedKey"]!.GetValue<string>());
        Assert.Equal(["test(T1): add failing tests", "fix(T1): Greet"], Subjects(world.Product, "main..fix/killed"));
    }

    [Fact]
    public async Task Timed_out_request_is_not_started()
    {
        using var world = new WalkWorld();
        var change = world.Change("timeout", tasks: 1);
        await using var env = await WalkEnvironment.Start();
        await PublishShortDeadline(env.Host);
        var bench = new ScriptedWorkbench(env.Host);
        bench.Register(change);
        var request = await ToWriteTests(env, bench, change);

        var stuck = await env.Host.WaitFor("timeout", e => State(e) == "buildStuck", Wait);

        // The request is still unmatched, so the list query returns it; the state check is what keeps the Workbench from starting it.
        Assert.Equal(request.Run.Key, RunKey(stuck));
        Assert.Contains(await bench.PendingSummaries(), s => s["id"]!.GetValue<string>() == "timeout");
        Assert.Empty(await bench.Pending());
        Assert.DoesNotContain(Directory.GetFiles(world.OutcomeDir), f => f.EndsWith(request.Run.Key + ".json", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Second_change_waits_for_the_first()
    {
        using var world = new WalkWorld();
        var first = world.Change("first", tasks: 1);
        var second = world.Change("second", tasks: 1);
        await using var env = await WalkEnvironment.Start();
        var host = env.Host;
        var bench = new ScriptedWorkbench(host);
        bench.Register(first);
        bench.Register(second);

        await ToWriteTests(env, bench, first);
        await Create(host, second);
        await bench.Serve("second", e => State(e) == "draftDecision");
        await Accept(host, second);

        // The second change is queued behind the first, which holds the repository.
        var held = await host.WaitFor(first.RepoEntity, e => e["data"]?["queue"]?.AsArray().Any(q => q!.GetValue<string>() == "second") == true, Wait);
        Assert.Equal("first", held["data"]!["holder"]!.GetValue<string>());
        Assert.Equal("awaitingRepos", State(await host.Entity("second")));
        Assert.DoesNotContain(await bench.Pending(), p => p.EntityId == "second");

        await bench.Serve("first", e => State(e) == "done" && e["status"]!.GetValue<string>() == "Completed");

        var request = await WaitPending(bench, "second", "writeTests");
        Assert.Equal("second", (await host.Entity(first.RepoEntity))["data"]!["holder"]!.GetValue<string>());
        Assert.Equal("fix/second", request.Run.Branch);
        Assert.Equal(["test(T1): add failing tests", "fix(T1): Greet"], Subjects(world.Product, "main..fix/first"));
        Assert.Empty(Subjects(world.Product, "main..fix/second"));
    }
}
