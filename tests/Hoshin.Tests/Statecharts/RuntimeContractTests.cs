using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Hoshin.Workflows.Activities;
using Microsoft.Extensions.Logging;
using Shokunin.Hosting;
using Shokunin.Statecharts.Runtime;
using Xunit;
using ActivityResult = Hoshin.Workflows.Activities.ActivityResult;

namespace Hoshin.Tests.Statecharts;

/// <summary>
/// Pins the Shokunin v0.3.0 runtime behaviors the Hoshin charts depend on (design, "What Hoshin needs from Shokunin's runtime"),
/// on the FileSystem host. They test the dependency: a failure here means a Shokunin release changed a behavior the charts rely on.
/// Elapsed times are read from the transition log's timestamps, not from the test's own clock.
/// </summary>
public sealed class RuntimeContractTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    // Long enough that a CI stall between creating an entity and submitting a command cannot let the activity finish first.
    private static readonly TimeSpan ProbeSleep = TimeSpan.FromSeconds(5);

    private static void Extra(IShokuninBuilder b)
    {
        ActivityCatalog.Register(b, "probe-settle", typeof(ProbeSettle));
        ActivityCatalog.Register(b, "probe-sleep-raise-ok", typeof(ProbeSleepRaiseOk));
        ActivityCatalog.Register(b, "probe-sleep-settle", typeof(ProbeSleepSettle));
        ActivityCatalog.Register(b, "probe-sleep-settle-y", typeof(ProbeSleepSettleY));
        ActivityCatalog.Register(b, "probe-count", typeof(ProbeCount));
    }

    private static string CounterFile(string entityId) => Path.Combine(Path.GetTempPath(), $"hoshin-contract-{entityId}.count");

    /// <summary>Publishes a probe chart from <c>Probes/</c> and creates an entity on it. With <paramref name="begin"/>, sends the kickoff command.</summary>
    private static async Task<string> Create(HostFixture host, string chart, JsonObject? data = null, bool begin = true)
    {
        var json = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Statecharts", "Probes", chart + ".statechart.json"));
        await host.PublishDefinition(json);
        var chartId = JsonNode.Parse(json)!["entityType"]!.GetValue<string>();
        return await CreateEntity(host, chartId, data ?? new JsonObject { ["seed"] = "x" }, begin);
    }

    private static async Task<string> CreateEntity(HostFixture host, string chartId, JsonObject data, bool begin)
    {
        var id = "e" + Guid.NewGuid().ToString("N");
        var body = new JsonObject { ["id"] = id, ["definitionId"] = chartId, ["data"] = data }.ToJsonString();
        using var response = await host.Client.PostAsync("/v1/entities", new StringContent(body, Encoding.UTF8, "application/json"));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        if (begin)
        {
            Assert.Equal("applied", await host.Command(id, "begin-" + id, "begin", new JsonObject()));
        }

        return id;
    }

    /// <summary>Posts a command and returns the first response: the HTTP status and the wire status of the receipt, before the command settles.</summary>
    private static async Task<(HttpStatusCode Http, string? Status)> Submit(HostFixture host, string entityId, string commandId, string evt)
    {
        var body = new JsonObject { ["commandId"] = commandId, ["event"] = evt, ["payload"] = new JsonObject() }.ToJsonString();
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await host.Client.PostAsync($"/v1/entities/{Uri.EscapeDataString(entityId)}/commands", content);
        var text = await response.Content.ReadAsStringAsync();
        var status = response.StatusCode == HttpStatusCode.Accepted ? JsonNode.Parse(text)?["status"]?.GetValue<string>() : null;
        return (response.StatusCode, status);
    }

    /// <summary>Polls the command receipt until it reads <paramref name="expected"/>, and returns the last status seen.</summary>
    private static async Task<string?> WaitForCommand(HostFixture host, string commandId, string expected, TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        string? status = null;
        while (DateTime.UtcNow < until)
        {
            using var receipt = await host.Client.GetAsync($"/v1/commands/{Uri.EscapeDataString(commandId)}");
            if (receipt.StatusCode == HttpStatusCode.OK)
            {
                status = JsonNode.Parse(await receipt.Content.ReadAsStringAsync())?["status"]?.GetValue<string>();
                if (status == expected)
                {
                    return status;
                }
            }

            await Task.Delay(50);
        }

        return status;
    }

    /// <summary>The time the entity first entered <paramref name="state"/>, from the transition log.</summary>
    private static async Task<DateTimeOffset> EnteredAt(HostFixture host, string id, string state)
    {
        using var response = await host.Client.GetAsync($"/v1/entities/{Uri.EscapeDataString(id)}/transitions");
        var log = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsArray();
        var record = log.First(t => t!["to"]!.GetValue<string>() == state)!;
        return record["at"]!.GetValue<DateTimeOffset>();
    }

    private static bool In(JsonObject entity, string state) => entity["state"]!.GetValue<string>() == state;

    [Fact]
    public async Task Deadline_survives_a_host_restart()
    {
        await using var host = await HostFixture.Start(extra: Extra);
        var id = await Create(host, "deadline-restart");
        var enteredWait = await EnteredAt(host, id, "wait");

        var restartAt = enteredWait.AddSeconds(2) - DateTimeOffset.UtcNow;
        if (restartAt > TimeSpan.Zero)
        {
            await Task.Delay(restartAt);
        }

        var restartBegan = DateTimeOffset.UtcNow - enteredWait;
        await host.Restart();
        await host.WaitFor(id, e => In(e, "late"), Wait);

        // The deadline is 10 s. Kept: it fires about 10 s after entry, whatever the restart cost.
        // Re-armed from scratch: it cannot fire before the restart began plus the full 10 s (about 12 s or more).
        var elapsed = (await EnteredAt(host, id, "late")) - enteredWait;
        Assert.True(elapsed >= TimeSpan.FromSeconds(9.5), $"Fired early: {elapsed}.");
        Assert.True(elapsed < restartBegan + TimeSpan.FromSeconds(9.75), $"Fired as if re-armed for the full duration after the restart: {elapsed}, restart began at {restartBegan}.");
    }

    [Fact]
    public async Task Overdue_deadline_fires_on_start()
    {
        await using var host = await HostFixture.Start(extra: Extra);
        var id = await Create(host, "deadline-overdue");
        var enteredWait = await EnteredAt(host, id, "wait");

        await host.Stop();
        await Task.Delay(TimeSpan.FromSeconds(5));
        await host.Resume();

        await host.WaitFor(id, e => In(e, "late"), TimeSpan.FromSeconds(3));
        Assert.True((await EnteredAt(host, id, "late")) - enteredWait >= TimeSpan.FromSeconds(3), "The deadline fired before it was due.");
    }

    [Fact]
    public async Task Deadline_is_kept_when_the_state_activity_settles()
    {
        await using var host = await HostFixture.Start(extra: Extra);
        var id = await Create(host, "deadline-after-activity");
        var enteredWait = await EnteredAt(host, id, "wait");

        var entity = await host.WaitFor(id, e => In(e, "late"), Wait);

        Assert.Equal(1, entity["data"]!["mark"]!.GetValue<int>());
        var elapsed = (await EnteredAt(host, id, "late")) - enteredWait;
        Assert.InRange(elapsed, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(8));
    }

    [Fact]
    public async Task Terminal_state_runs_its_activity_then_closes()
    {
        await using var host = await HostFixture.Start(extra: Extra);
        var id = await Create(host, "terminal-activity");

        var entity = await host.WaitFor(id, e => e["status"]!.GetValue<string>() == "Completed", Wait);

        Assert.Equal("end", entity["state"]!.GetValue<string>());
        Assert.NotNull(entity["closedAt"]);
        Assert.Equal(1, entity["data"]!["mark"]!.GetValue<int>());
    }

    [Fact]
    public async Task Unhandled_command_mid_activity_is_pending_then_applied()
    {
        await using var host = await HostFixture.Start(extra: Extra);
        var id = await Create(host, "busy-unhandled");
        var commandId = "poke-" + id;

        var first = await Submit(host, id, commandId, "poke");

        Assert.Equal(HttpStatusCode.Accepted, first.Http);
        Assert.Equal("pending", first.Status);
        Assert.Equal("applied", await WaitForCommand(host, commandId, "applied", Wait));
        await host.WaitFor(id, e => In(e, "poked"), Wait);
    }

    [Fact]
    public async Task Guard_failing_command_mid_activity_is_held_then_dropped()
    {
        await using var host = await HostFixture.Start(extra: Extra);
        var id = await Create(host, "busy-guard");
        var commandId = "poke-" + id;

        var first = await Submit(host, id, commandId, "poke");

        Assert.Equal(HttpStatusCode.Accepted, first.Http);
        Assert.Equal("pending", first.Status);
        Assert.Equal("dropped_unhandled", await WaitForCommand(host, commandId, "dropped_unhandled", Wait));
        var entity = await host.Entity(id);
        Assert.Equal("busy", entity["state"]!.GetValue<string>());
        Assert.Equal("y", entity["data"]!["key"]!.GetValue<string>());
    }

    [Fact]
    public async Task Handled_command_mid_activity_is_applied_at_once()
    {
        await using var host = await HostFixture.Start(extra: Extra);
        var id = await Create(host, "busy-handled");
        var commandId = "poke-" + id;

        var first = await Submit(host, id, commandId, "poke");

        Assert.Equal(HttpStatusCode.Accepted, first.Http);
        Assert.Equal("applied", first.Status);
        Assert.True(In(await host.Entity(id), "poked"));

        // The activity's result is discarded when it completes; give its five-second sleep time to finish, then check nothing was merged.
        await Task.Delay(TimeSpan.FromSeconds(7));
        var after = await host.Entity(id);
        Assert.True(In(after, "poked"));
        Assert.Null(after["data"]!["mark"]);
    }

    [Fact]
    public async Task Self_transition_reruns_the_entry_activity()
    {
        await using var host = await HostFixture.Start(extra: Extra);
        var id = await Create(host, "self-loop");
        await WaitForRuns(id, 1);

        Assert.Equal("applied", await host.Command(id, "again-1-" + id, "again", new JsonObject()));
        await WaitForRuns(id, 2);
        Assert.Equal("applied", await host.Command(id, "again-2-" + id, "again", new JsonObject()));
        await WaitForRuns(id, 3);

        await host.WaitFor(id, e => e["status"]!.GetValue<string>() == "WaitingOnHuman" && In(e, "loop"), Wait);
        Assert.Equal(3, File.ReadAllLines(CounterFile(id)).Length);
    }

    [Fact]
    public async Task Activity_prefixed_events_are_refused_at_intake()
    {
        await using var host = await HostFixture.Start(extra: Extra);
        var id = await Create(host, "pending-list", begin: false);

        var response = await Submit(host, id, "reserved-" + id, "activity.settled");

        Assert.Equal(HttpStatusCode.BadRequest, response.Http);
    }

    [Fact]
    public async Task List_filter_and_fields_find_pending_runs()
    {
        await using var host = await HostFixture.Start(extra: Extra);
        var first = await Create(host, "pending-list", Data(("run", "a"), ("kata", "a")), begin: false);
        var second = await Create(host, "pending-list", Data(("run", "b")), begin: false);
        var third = await Create(host, "pending-list", Data(("run", "c"), ("kata", "x")), begin: false);

        var query = "/v1/entities?type=probe&status=waitingOnHuman&filter=" + Uri.EscapeDataString("run.key != kata.key") + "&fields=run";
        using var response = await host.Client.GetAsync(query);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);

        var items = JsonNode.Parse(text)!["items"]!.AsArray();
        Assert.Equal(new[] { second, third }.Order(), items.Select(i => i!["id"]!.GetValue<string>()).Order());
        Assert.DoesNotContain(first, items.Select(i => i!["id"]!.GetValue<string>()));
        foreach (var item in items)
        {
            var data = item!["data"]!.AsObject();
            Assert.Equal(["run"], data.Select(p => p.Key).ToArray());
            Assert.NotNull(data["run"]!["key"]);
        }
    }

    private static JsonObject Data(params (string Name, string Key)[] fields)
    {
        var data = new JsonObject();
        foreach (var (name, key) in fields)
        {
            data[name] = new JsonObject { ["key"] = key };
        }

        return data;
    }

    private static async Task WaitForRuns(string id, int runs)
    {
        var until = DateTime.UtcNow + Wait;
        while (DateTime.UtcNow < until)
        {
            if (File.Exists(CounterFile(id)) && File.ReadAllLines(CounterFile(id)).Length >= runs)
            {
                return;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException($"Entity {id} did not reach {runs} activity runs within {Wait}.");
    }

    private static void Count(ActivityContext ctx) => File.AppendAllText(CounterFile(ctx.EntityId), "1\n");

    public sealed class ProbeSettle(ILogger<ProbeSettle> log, IEntityStore entities) : ActivityStep(log, entities)
    {
        protected override Task<ActivityResult> Run(ActivityContext ctx, CancellationToken ct) =>
            Task.FromResult(ActivityResult.Settle(new JsonObject { ["mark"] = 1 }));
    }

    public sealed class ProbeSleepRaiseOk(ILogger<ProbeSleepRaiseOk> log, IEntityStore entities) : ActivityStep(log, entities)
    {
        protected override async Task<ActivityResult> Run(ActivityContext ctx, CancellationToken ct)
        {
            await Task.Delay(ProbeSleep, ct);
            return ActivityResult.Raise("ok");
        }
    }

    public sealed class ProbeSleepSettle(ILogger<ProbeSleepSettle> log, IEntityStore entities) : ActivityStep(log, entities)
    {
        protected override async Task<ActivityResult> Run(ActivityContext ctx, CancellationToken ct)
        {
            await Task.Delay(ProbeSleep, ct);
            return ActivityResult.Settle(new JsonObject { ["mark"] = 1 });
        }
    }

    public sealed class ProbeSleepSettleY(ILogger<ProbeSleepSettleY> log, IEntityStore entities) : ActivityStep(log, entities)
    {
        protected override async Task<ActivityResult> Run(ActivityContext ctx, CancellationToken ct)
        {
            await Task.Delay(ProbeSleep, ct);
            return ActivityResult.Settle(new JsonObject { ["key"] = "y" });
        }
    }

    public sealed class ProbeCount(ILogger<ProbeCount> log, IEntityStore entities) : ActivityStep(log, entities)
    {
        protected override Task<ActivityResult> Run(ActivityContext ctx, CancellationToken ct)
        {
            Count(ctx);
            return Task.FromResult(ActivityResult.Settle(new JsonObject { ["mark"] = 1 }));
        }
    }
}
