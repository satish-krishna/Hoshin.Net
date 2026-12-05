using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Hoshin.Workflows.Activities;
using Hoshin.Workflows.Definitions;
using Microsoft.Extensions.Logging;
using Shokunin.Hosting;
using Shokunin.Statecharts.Runtime;
using Xunit;
using ActivityResult = Hoshin.Workflows.Activities.ActivityResult;

namespace Hoshin.Tests.Statecharts;

/// <summary>Runs the real charts' guards and the catalog publish on a real host.</summary>
public sealed class ChartRuntimeTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private static void Extra(IShokuninBuilder b)
    {
        ActivityCatalog.Register(b, "probe-judge", typeof(ProbeJudge));
        ActivityCatalog.Register(b, "probe-request", typeof(ProbeRequest));
    }

    [Fact]
    public async Task A_duplicate_kata_done_is_not_replayed_into_the_next_runs_window()
    {
        // The real Kata guard, on a probe chart: kata.done -> slow judge -> back into a Kata-like state whose request is still being written.
        var light = JsonNode.Parse(TrackDefinitions.All.Single(d => d.EntityType == "hoshin-light").Json)!.AsObject();
        var guard = light["states"]!["scaffold"]!["on"]!["kata.done"]![0]!["when"]!.GetValue<string>();
        var chart = new JsonObject
        {
            ["entityType"] = "probe-window",
            ["version"] = 1,
            ["dataSchema"] = light["dataSchema"]!.DeepClone(),
            ["initial"] = "wait",
            ["states"] = new JsonObject
            {
                ["wait"] = new JsonObject { ["on"] = new JsonObject { ["kata.done"] = new JsonArray(new JsonObject { ["when"] = guard, ["to"] = "judge" }) } },
                ["judge"] = new JsonObject { ["activity"] = "probe-judge", ["on"] = new JsonObject { ["again"] = new JsonArray(new JsonObject { ["to"] = "wait2" }) } },
                ["wait2"] = new JsonObject
                {
                    ["activity"] = "probe-request",
                    ["on"] = new JsonObject { ["kata.done"] = new JsonArray(new JsonObject { ["when"] = guard, ["to"] = "done" }) },
                },
                ["done"] = new JsonObject { ["terminal"] = true },
            },
        };

        await using var host = await HostFixture.Start(extra: Extra);
        await host.PublishDefinition(chart.ToJsonString());
        const string id = "window-entity";
        var body = new JsonObject { ["id"] = id, ["definitionId"] = "probe-window", ["data"] = new JsonObject { ["run"] = new JsonObject { ["key"] = "r1" } } }.ToJsonString();
        using var created = await host.Client.PostAsync("/v1/entities", new StringContent(body, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var outcome = new JsonObject { ["kata"] = new JsonObject { ["key"] = "r1" } };
        Assert.Equal("applied", await host.Command(id, "done-r1-first", "kata.done", outcome));

        // The judge is running. A second kata.done for the same run is held, because the judge handles no external event.
        var second = new JsonObject { ["commandId"] = "done-r1-second", ["event"] = "kata.done", ["payload"] = outcome.DeepClone() }.ToJsonString();
        using var posted = await host.Client.PostAsync($"/v1/entities/{id}/commands", new StringContent(second, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Accepted, posted.StatusCode);

        // The judge routes into wait2, whose request takes a moment. The held command replays in that window with data.run.key still r1.
        var settled = await host.WaitFor(id, e => e["state"]!.GetValue<string>() == "wait2" && e["data"]?["run"]?["key"]?.GetValue<string>() == "r2", Wait);
        Assert.Equal("wait2", settled["state"]!.GetValue<string>());

        var status = "pending";
        for (var until = DateTime.UtcNow + Wait; DateTime.UtcNow < until && status == "pending"; await Task.Delay(50))
        {
            using var receipt = await host.Client.GetAsync("/v1/commands/done-r1-second");
            status = JsonNode.Parse(await receipt.Content.ReadAsStringAsync())?["status"]?.GetValue<string>() ?? status;
        }

        Assert.StartsWith("dropped", status, StringComparison.Ordinal);
        Assert.Equal("wait2", (await host.Entity(id))["state"]!.GetValue<string>());

        // The run that was requested after the judge is the one that completes the step.
        Assert.Equal("applied", await host.Command(id, "done-r2", "kata.done", new JsonObject { ["kata"] = new JsonObject { ["key"] = "r2" } }));
        await host.WaitFor(id, e => e["state"]!.GetValue<string>() == "done", Wait);
    }

    [Fact]
    public async Task A_changed_definition_is_published_as_a_new_version_on_restart_and_an_unchanged_one_is_not()
    {
        var text = ProbeChart("first");
        await using var host = await HostFixture.Start(extra: b => ActivityCatalog.RegisterChart(b, "probe-republish", text));
        var v1 = await Definition(host);

        await host.Restart();
        var again = await Definition(host);
        Assert.Equal(v1["version"]!.ToJsonString(), again["version"]!.ToJsonString());

        text = ProbeChart("second");
        await host.Restart();
        var changed = await Definition(host);
        Assert.NotEqual(v1["version"]!.ToJsonString(), changed["version"]!.ToJsonString());
        Assert.Contains("second", changed.ToJsonString(), StringComparison.Ordinal);
    }

    private static string ProbeChart(string stateName) =>
        new JsonObject
        {
            ["entityType"] = "probe-republish",
            ["version"] = 1,
            ["dataSchema"] = new JsonObject { ["type"] = "object" },
            ["initial"] = stateName,
            ["states"] = new JsonObject { [stateName] = new JsonObject() },
        }.ToJsonString();

    private static async Task<JsonObject> Definition(HostFixture host)
    {
        using var response = await host.Client.GetAsync("/v1/definitions/probe-republish");
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        return JsonNode.Parse(text)!.AsObject();
    }

    public sealed class ProbeJudge(ILogger<ProbeJudge> log, IEntityStore entities) : ActivityStep(log, entities)
    {
        protected override async Task<ActivityResult> Run(ActivityContext ctx, CancellationToken ct)
        {
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
            return ActivityResult.Raise("again", new JsonObject { ["judgedKey"] = "r1" });
        }
    }

    public sealed class ProbeRequest(ILogger<ProbeRequest> log, IEntityStore entities) : ActivityStep(log, entities)
    {
        protected override async Task<ActivityResult> Run(ActivityContext ctx, CancellationToken ct)
        {
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
            return ActivityResult.Settle(new JsonObject { ["run"] = new JsonObject { ["key"] = "r2" } });
        }
    }
}
