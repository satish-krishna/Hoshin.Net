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
public sealed class ChartRulesTests : IAsyncLifetime
{
    private const string Light = "hoshin-light";
    private const string Repo = "hoshin-repo";

    private static readonly string[] KataSteps = ["draft", "scaffold", "writeTests", "implement", "review"];
    private static readonly string[] LightJudges = ["judgeDraft", "judgeScaffold", "judgeRed", "judgeGreen", "judgeReview", "taskStart"];
    private static readonly string[] RepoWorking = ["granting", "queueing", "releasing"];

    /// <summary>
    /// Events that arrive through the command intake. This list is kept by hand: add an event here when the chart gains an external one,
    /// because the working-state tests treat every event not listed as an activity outcome.
    /// </summary>
    private static readonly HashSet<string> ExternalEvents =
    [
        "start", "draft.accepted", "draft.revise", "draft.rejected", "repos.granted", "claim", "release", "task.restarted", "kata.done", "build", "reopen", "abandon", "stop",
    ];

    private static readonly HashSet<string> RepoOutcomes = ["granted", "queued", "freed", "handed", "release.ignored", "step.error"];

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

    private HostFixture? _host;
    private int _probes;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }

    /// <summary>
    /// Runs the real transition list of <paramref name="evt"/> on <paramref name="state"/> through a host, against an entity created with
    /// <paramref name="data"/>, and returns the state it lands in, or null when no transition holds (the command is dropped unhandled).
    /// A probe chart carries the chart's dataSchema and the state's own guards, in order, so this is the host evaluating the real guards.
    /// JMESPath && over strings returns a string, which is not a true guard, so the real guards compare with !=. One host serves a whole test.
    /// </summary>
    private async Task<string?> RoutesTo(string state, string evt, JsonObject data, string entityType = Light)
    {
        var source = Chart(entityType);
        var transitions = Transitions(source, state, evt).Select(t => t.DeepClone()).ToArray();
        var states = new JsonObject { ["s"] = new JsonObject { ["on"] = new JsonObject { ["probe"] = new JsonArray(transitions) } } };
        foreach (var target in transitions.Select(t => t["to"]!.GetValue<string>()).Distinct())
        {
            states[target] = new JsonObject();
        }

        var chartId = $"probe-route-{++_probes}";
        var chart = new JsonObject
        {
            ["entityType"] = chartId,
            ["version"] = 1,
            ["dataSchema"] = source["dataSchema"]!.DeepClone(),
            ["initial"] = "s",
            ["states"] = states,
        };
        _host ??= await HostFixture.Start();
        await _host.PublishDefinition(chart.ToJsonString());
        var id = "g" + Guid.NewGuid().ToString("N");
        var body = new JsonObject { ["id"] = id, ["definitionId"] = chartId, ["data"] = data }.ToJsonString();
        using var created = await _host.Client.PostAsync("/v1/entities", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        await _host.Command(id, "probe-" + id, "probe", new JsonObject());
        var landed = (await _host.Entity(id))["state"]!.GetValue<string>();
        return landed == "s" ? null : landed;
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

            var external = On(chart, name).Select(e => e.Key).Where(ExternalEvents.Contains).ToList();
            Assert.Equal(["kata.done"], external);

            var done = Transitions(chart, name, "kata.done").Single();
            Assert.Contains("data.kata.key == data.run.key", done["when"]!.GetValue<string>());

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
            Assert.DoesNotContain(On(light, name).Select(e => e.Key), ExternalEvents.Contains);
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

    private static JsonObject Accepted(params (string Doc, string? Blob)[] docs) =>
        new() { ["accepted"] = new JsonObject(docs.Select(d => KeyValuePair.Create(d.Doc, (JsonNode?)d.Blob))) };

    [Fact]
    public async Task Build_from_stopped_requires_an_accepted_plan()
    {
        var chart = Chart(Light);
        Assert.Equal("draft", TargetOf(chart, "stopped", "reopen"));
        Assert.Equal("abandoned", TargetOf(chart, "stopped", "abandon"));

        Assert.Equal("awaitingRepos", await RoutesTo("stopped", "build", Accepted(("intent", "i"), ("spec", "s"), ("plan", "p"))));
        Assert.Equal("awaitingRepos", await RoutesTo("stopped", "build", Accepted(("plan", "p"))));
        Assert.Null(await RoutesTo("stopped", "build", Accepted(("intent", "i"), ("spec", "s"))));
        Assert.Null(await RoutesTo("stopped", "build", Accepted(("plan", ""))));
        Assert.Null(await RoutesTo("stopped", "build", new JsonObject { ["request"] = "r" }));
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
        string[] docs = ["intent", "spec", "plan"];
        (string, string?)[] All() => docs.Select(d => (d, (string?)("blob-" + d))).ToArray();

        Assert.Equal("awaitingRepos", await RoutesTo("draftDecision", "draft.accepted", Accepted(All())));
        foreach (var doc in docs)
        {
            Assert.Null(await RoutesTo("draftDecision", "draft.accepted", Accepted(All().Where(d => d.Item1 != doc).ToArray())));
            Assert.Null(await RoutesTo("draftDecision", "draft.accepted", Accepted(All().Select(d => d.Item1 == doc ? (d.Item1, (string?)"") : d).ToArray())));
        }

        Assert.Null(await RoutesTo("draftDecision", "draft.accepted", new JsonObject()));
        Assert.Equal("draft", TargetOf(chart, "draftDecision", "draft.revise"));
        Assert.Equal("rejected", TargetOf(chart, "draftDecision", "draft.rejected"));
    }

    private static JsonObject Keys(string? run, string? kata, string? judged = null) => new()
    {
        ["run"] = run is null ? null : new JsonObject { ["key"] = run },
        ["kata"] = kata is null ? null : new JsonObject { ["key"] = kata },
        ["judgedKey"] = judged,
    };

    [Fact]
    public async Task The_kata_done_guard_passes_only_the_current_unjudged_run()
    {
        // The guard is identical on every Kata state, so one state stands for the five; the first test pins that they share it.
        var chart = Chart(Light);
        var guards = KataSteps.Select(k => Transitions(chart, k, "kata.done").Single()["when"]!.GetValue<string>()).Distinct().ToList();
        Assert.Single(guards);

        Assert.Equal("judgeScaffold", await RoutesTo("scaffold", "kata.done", Keys("r1", "r1")));
        Assert.Equal("judgeScaffold", await RoutesTo("scaffold", "kata.done", Keys("r2", "r2", "r1")));
        Assert.Null(await RoutesTo("scaffold", "kata.done", Keys("r1", "r2")));
        Assert.Null(await RoutesTo("scaffold", "kata.done", Keys(null, null)));
        Assert.Null(await RoutesTo("scaffold", "kata.done", Keys(null, "r1")));
        Assert.Null(await RoutesTo("scaffold", "kata.done", Keys("", "")));
        Assert.Null(await RoutesTo("scaffold", "kata.done", Keys("r1", "r1", "r1")));
        Assert.Null(await RoutesTo("scaffold", "kata.done", new JsonObject()));
    }

    [Fact]
    public void The_master_pull_request_url_is_declared_like_the_product_one()
    {
        // Publish writes both urls; every key an activity writes is declared, so the Workbench can read them from the schema.
        var properties = Chart(Light)["dataSchema"]!["properties"]!.AsObject();

        Assert.NotNull(properties["masterPrUrl"]);
        Assert.Equal(properties["prUrl"]!.ToJsonString(), properties["masterPrUrl"]!.ToJsonString());
    }

    [Fact]
    public async Task Task_ready_routes_tests_first_then_signatures_then_write_tests()
    {
        static JsonObject Task(bool? signatures, bool? committed) => new()
        {
            ["task"] = new JsonObject { ["id"] = "t1", ["hasSignatures"] = signatures, ["testsCommitted"] = committed },
        };

        Assert.Equal("implement", await RoutesTo("taskStart", "task.ready", Task(true, true)));
        Assert.Equal("implement", await RoutesTo("taskStart", "task.ready", Task(false, true)));
        Assert.Equal("scaffold", await RoutesTo("taskStart", "task.ready", Task(true, false)));
        Assert.Equal("writeTests", await RoutesTo("taskStart", "task.ready", Task(false, false)));
        Assert.Equal("writeTests", await RoutesTo("taskStart", "task.ready", Task(null, null)));
        Assert.Equal("writeTests", await RoutesTo("taskStart", "task.ready", new JsonObject()));
    }

    [Fact]
    public async Task Tasks_done_at_task_start_goes_to_review()
    {
        Assert.Equal("review", await RoutesTo("taskStart", "tasks.done", new JsonObject()));
    }

    [Fact]
    public async Task Task_passed_goes_on_only_when_the_counters_say_so()
    {
        static JsonObject Counters(int? index, int? count) => new() { ["taskIndex"] = index, ["taskCount"] = count };

        Assert.Equal("taskStart", await RoutesTo("judgeGreen", "task.passed", Counters(1, 3)));
        Assert.Equal("review", await RoutesTo("judgeGreen", "task.passed", Counters(3, 3)));
        Assert.Equal("review", await RoutesTo("judgeGreen", "task.passed", Counters(4, 3)));
        Assert.Equal("buildStuck", await RoutesTo("judgeGreen", "task.passed", Counters(null, 3)));
        Assert.Equal("buildStuck", await RoutesTo("judgeGreen", "task.passed", Counters(2, null)));
        Assert.Equal("buildStuck", await RoutesTo("judgeGreen", "task.passed", new JsonObject()));
    }

    [Fact]
    public async Task Task_failed_retries_only_while_attempts_are_left()
    {
        static JsonObject Attempts(int? attempt, int? max) => new() { ["attempt"] = attempt, ["maxAttempts"] = max };

        Assert.Equal("implement", await RoutesTo("judgeGreen", "task.failed", Attempts(1, 3)));
        Assert.Equal("buildStuck", await RoutesTo("judgeGreen", "task.failed", Attempts(3, 3)));
        Assert.Equal("buildStuck", await RoutesTo("judgeGreen", "task.failed", Attempts(null, 3)));
        Assert.Equal("buildStuck", await RoutesTo("judgeGreen", "task.failed", Attempts(1, null)));
        Assert.Equal("buildStuck", await RoutesTo("judgeGreen", "task.failed", new JsonObject()));
    }

    [Fact]
    public async Task A_repo_working_state_that_fails_returns_to_held_when_it_has_a_holder_else_free()
    {
        foreach (var state in RepoWorking)
        {
            Assert.Equal("held", await RoutesTo(state, "step.error", new JsonObject { ["holder"] = "change-a" }, Repo));
            Assert.Equal("free", await RoutesTo(state, "step.error", new JsonObject { ["holder"] = null }, Repo));
            Assert.Equal("free", await RoutesTo(state, "step.error", new JsonObject { ["holder"] = "" }, Repo));
            Assert.Equal("free", await RoutesTo(state, "step.error", new JsonObject(), Repo));
        }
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
        Assert.Equal("stopped", TargetOf(chart, "buildStuck", "stop"));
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
