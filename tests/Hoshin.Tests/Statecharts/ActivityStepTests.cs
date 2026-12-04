using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Hoshin.Workflows.Activities;
using Microsoft.Extensions.Logging;
using Shokunin.Hosting;
using Shokunin.Statecharts.Runtime;
using Xunit;

namespace Hoshin.Tests.Statecharts;

public sealed class ActivityStepTests
{
    private const string ProbeChart = """
        {
          "entityType": "probe",
          "version": 1,
          "dataSchema": { "type": "object" },
          "initial": "start",
          "states": {
            "start": { "on": { "begin": [ { "to": "a" } ] } },
            "a": {
              "activity": "ACTIVITY",
              "on": {
                "go": [ { "to": "b" } ],
                "step.error": [ { "to": "b" } ]
              }
            },
            "b": { }
          }
        }
        """;

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private static string CounterFile(string entityId) => Path.Combine(Path.GetTempPath(), $"hoshin-probe-{entityId}.count");

    private static void Extra(IShokuninBuilder b)
    {
        ActivityCatalog.Register(b, "probe-settle", typeof(ProbeSettle));
        ActivityCatalog.Register(b, "probe-raise", typeof(ProbeRaise));
        ActivityCatalog.Register(b, "probe-throw", typeof(ProbeThrow));
    }

    private static async Task<string> CreateProbe(HostFixture host, string activity)
    {
        var chartId = "probe-" + activity;
        await host.PublishDefinition(ProbeChart.Replace("\"probe\"", $"\"{chartId}\"", StringComparison.Ordinal).Replace("ACTIVITY", activity, StringComparison.Ordinal));
        return await CreateEntity(host, chartId);
    }

    private static async Task<string> CreateEntity(HostFixture host, string chartId)
    {
        var id = "e" + Guid.NewGuid().ToString("N");
        var body = new JsonObject { ["id"] = id, ["definitionId"] = chartId, ["data"] = new JsonObject { ["seed"] = "x" } }.ToJsonString();
        using var response = await host.Client.PostAsync("/v1/entities", new StringContent(body, Encoding.UTF8, "application/json"));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        Assert.Equal("applied", await host.Command(id, "begin-" + id, "begin", new JsonObject()));
        return id;
    }

    [Fact]
    public async Task Settle_merges_payload_and_rests_waiting()
    {
        await using var host = await HostFixture.Start(extra: Extra);
        var id = await CreateProbe(host, "probe-settle");

        var entity = await host.WaitFor(id, e => e["data"]?["mark"] is not null, Wait);

        Assert.Equal("a", entity["state"]!.GetValue<string>());
        Assert.Equal("WaitingOnHuman", entity["status"]!.GetValue<string>());
        Assert.Equal(1, entity["data"]!["mark"]!.GetValue<int>());
        Assert.Equal("x", entity["data"]!["seed"]!.GetValue<string>());

        await host.Restart();
        await Task.Delay(TimeSpan.FromSeconds(2));

        var after = await host.Entity(id);
        Assert.Equal("a", after["state"]!.GetValue<string>());
        Assert.Single(File.ReadAllLines(CounterFile(id)));
    }

    [Fact]
    public async Task Raise_moves_the_entity()
    {
        await using var host = await HostFixture.Start(extra: Extra);
        var id = await CreateProbe(host, "probe-raise");

        var entity = await host.WaitFor(id, e => e["state"]!.GetValue<string>() == "b", Wait);

        Assert.Equal(2, entity["data"]!["mark"]!.GetValue<int>());
    }

    [Fact]
    public async Task Exception_becomes_step_error()
    {
        await using var host = await HostFixture.Start(extra: Extra);
        var id = await CreateProbe(host, "probe-throw");

        var entity = await host.WaitFor(id, e => e["state"]!.GetValue<string>() == "b", Wait);

        Assert.Equal("InvalidOperationException: boom", entity["data"]!["lastError"]!.GetValue<string>());
        Assert.Equal("a", entity["data"]!["stuckFrom"]!.GetValue<string>());
    }

    [Fact]
    public async Task Activity_workflows_survive_restart_without_republishing()
    {
        await using var host = await HostFixture.Start(extra: Extra);
        await host.PublishDefinition(ProbeChart.Replace("\"probe\"", "\"probe-again\"", StringComparison.Ordinal).Replace("ACTIVITY", "probe-settle", StringComparison.Ordinal));

        await host.Restart();
        var id = await CreateEntity(host, "probe-again");

        var entity = await host.WaitFor(id, e => e["data"]?["mark"] is not null, Wait);
        Assert.Equal(1, entity["data"]!["mark"]!.GetValue<int>());
    }

    [Fact]
    public void Raise_requires_an_event_name()
    {
        Assert.Throws<ArgumentException>(() => ActivityResult.Raise(" "));
    }

    [Fact]
    public void Settle_has_no_event()
    {
        var result = ActivityResult.Settle(new JsonObject { ["k"] = 1 });

        Assert.Null(result.Event);
        Assert.Equal(1, result.Payload!["k"]!.GetValue<int>());
    }

    [Fact]
    public void Context_reads_typed_values()
    {
        var data = new JsonObject { ["s"] = "v", ["i"] = 4, ["o"] = new JsonObject { ["x"] = 1 } };
        var ctx = new ActivityContext("e1", 7, "a", data);

        Assert.Equal("v", ctx.Str("s"));
        Assert.Null(ctx.OptStr("missing"));
        Assert.Equal("v", ctx.OptStr("s"));
        Assert.Equal(4, ctx.Int("i"));
        Assert.Equal(9, ctx.Int("missing", 9));
        Assert.NotNull(ctx.Obj("o"));
        Assert.Null(ctx.Obj("s"));
        Assert.Throws<InvalidOperationException>(() => ctx.Str("missing"));
        Assert.Equal(("e1", 7L, "a"), (ctx.EntityId, ctx.Seq, ctx.State));
    }

    private static void Count(ActivityContext ctx) => File.AppendAllText(CounterFile(ctx.EntityId), "1\n");

    public sealed class ProbeSettle(ILogger<ProbeSettle> log, IEntityStore entities) : ActivityStep(log, entities)
    {
        protected override Task<ActivityResult> Run(ActivityContext ctx, CancellationToken ct)
        {
            Count(ctx);
            return Task.FromResult(ActivityResult.Settle(new JsonObject { ["mark"] = 1 }));
        }
    }

    public sealed class ProbeRaise(ILogger<ProbeRaise> log, IEntityStore entities) : ActivityStep(log, entities)
    {
        protected override Task<ActivityResult> Run(ActivityContext ctx, CancellationToken ct)
        {
            Count(ctx);
            return Task.FromResult(ActivityResult.Raise("go", new JsonObject { ["mark"] = 2 }));
        }
    }

    public sealed class ProbeThrow(ILogger<ProbeThrow> log, IEntityStore entities) : ActivityStep(log, entities)
    {
        protected override Task<ActivityResult> Run(ActivityContext ctx, CancellationToken ct) =>
            throw new InvalidOperationException("boom");
    }
}
