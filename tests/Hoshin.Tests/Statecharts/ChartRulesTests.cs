using System.Net;
using System.Text.Json.Nodes;
using Hoshin.Workflows;
using Hoshin.Workflows.Definitions;
using Xunit;

namespace Hoshin.Tests.Statecharts;

/// <summary>
/// Pins the states, events, guards and data fields of the two charts, which every later step runs inside. The tests read the embedded
/// chart JSON through <see cref="TrackDefinitions"/>, so they test what the host publishes.
/// </summary>
public sealed class ChartRulesTests
{
    private const string Light = "hoshin-light";
    private const string Repo = "hoshin-repo";

    private static readonly string[] KataSteps = ["draft", "scaffold", "writeTests", "implement", "review"];
    private static readonly string[] LightJudges = ["judgeDraft", "judgeScaffold", "judgeRed", "judgeGreen", "judgeReview", "taskStart"];
    private static readonly string[] RepoWorking = ["granting", "queueing", "releasing"];

    /// <summary>Events that arrive through the command intake. Everything else on a state is an activity outcome or a deadline.</summary>
    private static readonly HashSet<string> External =
    [
        "start", "draft.accepted", "draft.revise", "draft.rejected", "repos.granted", "claim", "release", "task.restarted", "kata.done", "build", "reopen", "abandon",
    ];

    private static readonly HashSet<string> RepoOutcomes = ["granted", "queued", "freed", "handed", "release.ignored"];

    private static readonly HashSet<string> ActivityIds =
    [
        "request-run", "judge-draft", "claim-repos", "release-repos", "task-start", "judge-scaffold", "judge-red", "judge-green", "judge-review", "publish",
        "repo-grant", "repo-queue", "repo-release",
    ];

    private static JsonObject Chart(string entityType)
    {
        var json = TrackDefinitions.All.Single(d => d.EntityType == entityType).Json;
        return JsonNode.Parse(json)!.AsObject();
    }

    private static JsonObject States(JsonObject chart) => chart["states"]!.AsObject();

    private static JsonObject State(JsonObject chart, string name) => States(chart)[name]!.AsObject();

    private static string? Activity(JsonObject chart, string name) => State(chart, name)["activity"]?.GetValue<string>();

    private static JsonObject On(JsonObject chart, string name) => State(chart, name)["on"]?.AsObject() ?? [];

    private static IEnumerable<JsonObject> Transitions(JsonObject chart, string state, string evt) =>
        On(chart, state)[evt]?.AsArray().Select(t => t!.AsObject()) ?? [];

    private static IEnumerable<string> Targets(JsonObject chart, string state) =>
        On(chart, state).SelectMany(e => e.Value!.AsArray().Select(t => t!["to"]!.GetValue<string>()));

    private static string TargetOf(JsonObject chart, string state, string evt) =>
        Transitions(chart, state, evt).Last()["to"]!.GetValue<string>();

    /// <summary>The states a change holds the repository in: reachable from <c>awaitingRepos</c> without passing through a state whose entry releases.</summary>
    private static HashSet<string> HoldingByReachability(JsonObject light)
    {
        var seen = new HashSet<string>();
        var queue = new Queue<string>();
        queue.Enqueue("awaitingRepos");
        seen.Add("awaitingRepos");
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var next in Targets(light, current))
            {
                if (Activity(light, next) == "release-repos" || !seen.Add(next))
                {
                    continue;
                }

                queue.Enqueue(next);
            }
        }

        return seen;
    }

    /// <summary>
    /// Evaluates a guard the way the host does: a probe chart with the light chart's dataSchema routes one event to <c>yes</c> when the guard holds
    /// and to <c>no</c> otherwise, for an entity created with <paramref name="data"/>. JMESPath `&&` over strings returns a string, which is not
    /// a true guard, so the real guards compare with `!=`.
    /// </summary>
    private static async Task<bool> GuardHolds(string guard, JsonObject data)
    {
        var chart = new JsonObject
        {
            ["entityType"] = "probe-guard",
            ["version"] = 1,
            ["dataSchema"] = Chart(Light)["dataSchema"]!.DeepClone(),
            ["initial"] = "s",
            ["states"] = new JsonObject
            {
                ["s"] = new JsonObject { ["on"] = new JsonObject { ["probe"] = new JsonArray(new JsonObject { ["when"] = guard, ["to"] = "yes" }, new JsonObject { ["to"] = "no" }) } },
                ["yes"] = new JsonObject(),
                ["no"] = new JsonObject(),
            },
        };
        await using var host = await HostFixture.Start();
        await host.PublishDefinition(chart.ToJsonString());
        var id = "g" + Guid.NewGuid().ToString("N");
        var body = new JsonObject { ["id"] = id, ["definitionId"] = "probe-guard", ["data"] = data }.ToJsonString();
        using var created = await host.Client.PostAsync("/v1/entities", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal("applied", await host.Command(id, "probe-" + id, "probe", new JsonObject()));
        return (await host.Entity(id))["state"]!.GetValue<string>() == "yes";
    }

    [Fact]
    public async Task Both_charts_publish_to_the_host()
    {
        await using var host = await HostFixture.Start();

        foreach (var (entityType, json) in TrackDefinitions.All)
        {
            // Publishing the same text again is idempotent, so this also proves the host accepts what AddHoshinWorkflows published on start.
            await host.PublishDefinition(json);
            using var read = await host.Client.GetAsync($"/v1/definitions/{entityType}");
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        }

        Assert.Equal([Light, Repo], TrackDefinitions.All.Select(d => d.EntityType).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(Light)]
    [InlineData(Repo)]
    public void Every_state_is_reachable_and_every_target_exists(string entityType)
    {
        var chart = Chart(entityType);
        var all = States(chart).Select(s => s.Key).ToHashSet();
        Assert.Contains(chart["initial"]!.GetValue<string>(), all);

        foreach (var state in all)
        {
            foreach (var target in Targets(chart, state))
            {
                Assert.True(all.Contains(target), $"{entityType}.{state} targets unknown state '{target}'");
            }
        }

        var seen = new HashSet<string> { chart["initial"]!.GetValue<string>() };
        var queue = new Queue<string>(seen);
        while (queue.Count > 0)
        {
            foreach (var next in Targets(chart, queue.Dequeue()))
            {
                if (seen.Add(next))
                {
                    queue.Enqueue(next);
                }
            }
        }

        Assert.Equal(all.Order(StringComparer.Ordinal), seen.Order(StringComparer.Ordinal));

        foreach (var state in all)
        {
            var activity = Activity(chart, state);
            Assert.True(activity is null || ActivityIds.Contains(activity), $"{entityType}.{state} names unknown activity '{activity}'");
        }
    }

    [Fact]
    public void The_light_chart_starts_in_a_state_with_no_activity_that_only_takes_start()
    {
        var chart = Chart(Light);
        Assert.Equal("created", chart["initial"]!.GetValue<string>());
        Assert.Null(Activity(chart, "created"));
        Assert.Equal(["start"], On(chart, "created").Select(e => e.Key));
        Assert.Equal("draft", TargetOf(chart, "created", "start"));
        Assert.Null(Activity(Chart(Repo), Chart(Repo)["initial"]!.GetValue<string>()));
    }

    [Fact]
    public void Kata_step_states_wait_only_on_guarded_kata_done()
    {
        var chart = Chart(Light);
        foreach (var name in KataSteps)
        {
            Assert.Equal("request-run", Activity(chart, name));

            var external = On(chart, name).Select(e => e.Key).Where(External.Contains).ToList();
            Assert.Equal(["kata.done"], external);

            var done = Transitions(chart, name, "kata.done").Single();
            Assert.Equal("data.kata.key == data.run.key", done["when"]!.GetValue<string>());

            var deadline = State(chart, name)["deadline"]!.AsObject();
            Assert.Equal("7.00:00:00", deadline["after"]!.GetValue<string>());
            Assert.Equal($"{name}.timedOut", deadline["emit"]!.GetValue<string>());
            Assert.Single(Transitions(chart, name, $"{name}.timedOut"));
        }
    }

    [Fact]
    public void Working_states_handle_no_external_event()
    {
        var repo = Chart(Repo);
        foreach (var name in RepoWorking)
        {
            Assert.NotNull(Activity(repo, name));
            Assert.All(On(repo, name).Select(e => e.Key), evt => Assert.Contains(evt, RepoOutcomes));
        }

        Assert.Null(Activity(repo, "free"));
        Assert.Null(Activity(repo, "held"));

        var light = Chart(Light);
        foreach (var name in LightJudges)
        {
            Assert.NotNull(Activity(light, name));
            Assert.DoesNotContain(On(light, name).Select(e => e.Key), External.Contains);
        }
    }

    [Fact]
    public void Release_runs_on_entry_to_done_stopped_and_draftDecision()
    {
        var chart = Chart(Light);
        foreach (var name in new[] { "done", "stopped", "draftDecision" })
        {
            Assert.Equal("release-repos", Activity(chart, name));
        }

        Assert.True(State(chart, "done")["terminal"]!.GetValue<bool>());
        Assert.Null(Activity(chart, "abandoned"));
        Assert.Null(Activity(chart, "rejected"));
    }

    [Fact]
    public void Holding_states_are_the_ones_the_repo_lock_checks()
    {
        var chart = Chart(Light);
        var holding = HoldingByReachability(chart);
        Assert.Equal(holding.Order(StringComparer.Ordinal), HoldingStates.Light.Order(StringComparer.Ordinal));
        Assert.Contains("buildStuck", HoldingStates.Light);
        Assert.Contains("awaitingRepos", HoldingStates.Light);
        Assert.Contains("publish", HoldingStates.Light);
        Assert.DoesNotContain("stopped", HoldingStates.Light);
        Assert.DoesNotContain("draftDecision", HoldingStates.Light);
    }

    [Fact]
    public async Task Build_from_stopped_requires_an_accepted_plan()
    {
        var chart = Chart(Light);
        var build = Transitions(chart, "stopped", "build").Single();
        Assert.Equal("awaitingRepos", build["to"]!.GetValue<string>());
        var guard = build["when"]!.GetValue<string>();
        Assert.True(await GuardHolds(guard, new JsonObject { ["accepted"] = new JsonObject { ["intent"] = "i", ["spec"] = "s", ["plan"] = "p" } }));
        Assert.False(await GuardHolds(guard, new JsonObject { ["accepted"] = new JsonObject { ["intent"] = "i", ["spec"] = "s" } }));
        Assert.False(await GuardHolds(guard, new JsonObject { ["accepted"] = new JsonObject { ["plan"] = "" } }));
        Assert.False(await GuardHolds(guard, new JsonObject { ["request"] = "r" }));
        Assert.Equal("draft", TargetOf(chart, "stopped", "reopen"));
        Assert.Equal("abandoned", TargetOf(chart, "stopped", "abandon"));
    }

    [Fact]
    public void Every_activity_state_after_acceptance_routes_drift_to_draftDecision()
    {
        var chart = Chart(Light);
        var withActivity = HoldingStates.Light.Where(s => Activity(chart, s) is not null).ToList();
        Assert.Equal(11, withActivity.Count);
        foreach (var name in withActivity)
        {
            Assert.Equal("draftDecision", TargetOf(chart, name, "draft.changedAfterAccept"));
        }
    }

    [Fact]
    public async Task Accept_requires_all_three_blob_ids()
    {
        var chart = Chart(Light);
        var accept = Transitions(chart, "draftDecision", "draft.accepted").Single();
        var guard = accept["when"]!.GetValue<string>();
        string[] docs = ["intent", "spec", "plan"];
        JsonObject Accepted(string? missing, string? blank = null) => new()
        {
            ["accepted"] = new JsonObject(docs.Where(d => d != missing).Select(d => KeyValuePair.Create(d, (JsonNode?)(d == blank ? "" : "blob-" + d)))),
        };

        Assert.True(await GuardHolds(guard, Accepted(null)));
        foreach (var doc in docs)
        {
            Assert.False(await GuardHolds(guard, Accepted(missing: doc)), $"accept passed without accepted.{doc}");
            Assert.False(await GuardHolds(guard, Accepted(null, blank: doc)), $"accept passed with a blank accepted.{doc}");
        }

        Assert.False(await GuardHolds(guard, new JsonObject()));

        Assert.Equal("awaitingRepos", accept["to"]!.GetValue<string>());
        Assert.Equal("draft", TargetOf(chart, "draftDecision", "draft.revise"));
        Assert.Equal("rejected", TargetOf(chart, "draftDecision", "draft.rejected"));
    }

    [Fact]
    public void Every_guard_reads_only_declared_data_fields()
    {
        foreach (var entityType in new[] { Light, Repo })
        {
            var chart = Chart(entityType);
            var declared = chart["dataSchema"]!["properties"]!.AsObject().Select(p => p.Key).ToHashSet();
            foreach (var state in States(chart))
            {
                foreach (var transition in On(chart, state.Key).SelectMany(e => e.Value!.AsArray()))
                {
                    var guard = transition!["when"]?.GetValue<string>();
                    foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(guard ?? string.Empty, @"data\.(\w+)"))
                    {
                        Assert.Contains(m.Groups[1].Value, declared);
                    }
                }
            }
        }
    }

    [Fact]
    public void The_loop_routes_failures_to_buildStuck_and_everything_else_to_stopped()
    {
        var chart = Chart(Light);
        foreach (var name in new[] { "taskStart", "scaffold", "judgeScaffold", "writeTests", "judgeRed", "implement", "judgeGreen" })
        {
            Assert.Equal("buildStuck", TargetOf(chart, name, "step.error"));
        }

        foreach (var name in new[] { "scaffold", "writeTests", "implement" })
        {
            Assert.Equal("buildStuck", TargetOf(chart, name, $"{name}.timedOut"));
        }

        foreach (var name in new[] { "draft", "judgeDraft", "awaitingRepos", "review", "judgeReview", "publish" })
        {
            Assert.Equal("stopped", TargetOf(chart, name, "step.error"));
        }

        Assert.Equal("stopped", TargetOf(chart, "review", "review.timedOut"));
        Assert.Equal("stopped", TargetOf(chart, "draft", "draft.timedOut"));
        Assert.Equal("stopped", TargetOf(chart, "judgeReview", "review.findings"));
        Assert.Equal("stopped", TargetOf(chart, "judgeReview", "review.high"));
        Assert.Equal("stopped", TargetOf(chart, "publish", "publish.failed"));
        Assert.Equal("taskStart", TargetOf(chart, "buildStuck", "task.restarted"));
        Assert.Equal("done", TargetOf(chart, "publish", "publish.succeeded"));
    }

    [Fact]
    public void The_repo_chart_maps_each_outcome_to_the_lock_diagram()
    {
        var chart = Chart(Repo);
        Assert.Equal("granting", TargetOf(chart, "free", "claim"));
        Assert.Equal("queueing", TargetOf(chart, "held", "claim"));
        Assert.Equal("releasing", TargetOf(chart, "held", "release"));
        Assert.Equal("held", TargetOf(chart, "granting", "granted"));
        Assert.Equal("held", TargetOf(chart, "queueing", "queued"));
        Assert.Equal("free", TargetOf(chart, "releasing", "freed"));
        Assert.Equal("granting", TargetOf(chart, "releasing", "handed"));
        Assert.Equal("held", TargetOf(chart, "releasing", "release.ignored"));
        Assert.Equal("repo-grant", Activity(chart, "granting"));
        Assert.Equal("repo-queue", Activity(chart, "queueing"));
        Assert.Equal("repo-release", Activity(chart, "releasing"));
    }
}
