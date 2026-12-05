using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Hoshin.Workflows.Definitions;
using Xunit;

namespace Hoshin.Tests.Statecharts;

/// <summary>The repository lock on a real host: the real <c>hoshin-repo</c> chart and activities, against stub change entities shaped like <c>hoshin-light</c>.</summary>
public sealed class RepoLockTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);
    private static readonly string Repo = Hoshin.Workflows.Steps.RepoLock.EntityId(Path);
    private const string Path = "C:/work/Alpha";

    private static JsonNode LightSchema() =>
        JsonNode.Parse(TrackDefinitions.All.Single(d => d.EntityType == "hoshin-light").Json)!["dataSchema"]!.DeepClone();

    /// <summary>A change stub that runs the real <c>claim-repos</c> and <c>release-repos</c> activities from states named like hoshin-light's.</summary>
    private static string ActiveChange() => new JsonObject
    {
        ["entityType"] = "probe-change",
        ["version"] = 1,
        ["dataSchema"] = LightSchema(),
        ["initial"] = "created",
        ["states"] = new JsonObject
        {
            ["created"] = On(("start", "awaitingRepos"), ("skip", "draftDecision")),
            ["awaitingRepos"] = Guarded(With("claim-repos", ("repos.granted", "taskStart"), ("drift", "draftDecision"), ("step.error", "errored"))),
            ["taskStart"] = On(("drift", "draftDecision"), ("repos.granted", "regranted")),
            ["regranted"] = On(),
            ["draftDecision"] = With("release-repos", ("again", "awaitingRepos"), ("step.error", "errored")),
            ["errored"] = On(),
        },
    }.ToJsonString();

    /// <summary>A change stub with no activities, so a test decides exactly what the repository sees.</summary>
    private static string PassiveChange() => new JsonObject
    {
        ["entityType"] = "probe-stub",
        ["version"] = 1,
        ["dataSchema"] = LightSchema(),
        ["initial"] = "awaitingRepos",
        ["states"] = new JsonObject
        {
            ["awaitingRepos"] = Guarded(On(("repos.granted", "taskStart"), ("drift", "draftDecision"))),
            ["taskStart"] = On(("drift", "draftDecision"), ("repos.granted", "regranted")),
            ["regranted"] = On(),
            ["draftDecision"] = On(("again", "awaitingRepos")),
        },
    }.ToJsonString();


    /// <summary>A change stub whose claim settles late (after a delay), so a grant can land while the claim activity is still running.</summary>
    private static string SlowChange() => new JsonObject
    {
        ["entityType"] = "probe-slow",
        ["version"] = 1,
        ["dataSchema"] = LightSchema(),
        ["initial"] = "created",
        ["states"] = new JsonObject
        {
            ["created"] = On(("start", "awaitingRepos")),
            ["awaitingRepos"] = Guarded(With("probe-slow-claim", ("repos.granted", "taskStart"))),
            ["taskStart"] = On(),
        },
    }.ToJsonString();

    /// <summary>Puts the real <c>hoshin-light</c> guard on the stub's <c>repos.granted</c> transition.</summary>
    private static JsonObject Guarded(JsonObject state)
    {
        var light = JsonNode.Parse(TrackDefinitions.All.Single(d => d.EntityType == "hoshin-light").Json)!;
        var guard = light["states"]!["awaitingRepos"]!["on"]!["repos.granted"]![0]!["when"]!.GetValue<string>();
        state["on"]!["repos.granted"]![0]!["when"] = guard;
        return state;
    }

    private static JsonObject Claimant(string change) => new() { ["claimant"] = change, ["claimSeq"] = 1 };

    public sealed class ProbeSlowClaim(Microsoft.Extensions.Logging.ILogger<ProbeSlowClaim> log, Shokunin.Statecharts.Runtime.IEntityStore entities)
        : Hoshin.Workflows.Activities.ActivityStep(log, entities)
    {
        protected override async Task<Hoshin.Workflows.Activities.ActivityResult> Run(Hoshin.Workflows.Activities.ActivityContext ctx, CancellationToken ct)
        {
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
            return Hoshin.Workflows.Activities.ActivityResult.Settle(new JsonObject { ["claimSeq"] = 5 });
        }
    }
    private static JsonObject On(params (string Evt, string To)[] transitions) => With(null, transitions);

    private static JsonObject With(string? activity, params (string Evt, string To)[] transitions)
    {
        var on = new JsonObject();
        foreach (var (evt, to) in transitions)
        {
            on[evt] = new JsonArray(new JsonObject { ["to"] = to });
        }

        var state = new JsonObject { ["on"] = on };
        if (activity is not null)
        {
            state["activity"] = activity;
        }

        return state;
    }

    private static async Task<HostFixture> Host()
    {
        var host = await HostFixture.Start(extra: b => Hoshin.Workflows.Activities.ActivityCatalog.Register(b, "probe-slow-claim", typeof(ProbeSlowClaim)));
        await host.PublishDefinition(ActiveChange());
        await host.PublishDefinition(PassiveChange());
        await host.PublishDefinition(SlowChange());
        return host;
    }

    private static async Task Create(HostFixture host, string id, string definition, JsonObject? data = null)
    {
        var body = new JsonObject
        {
            ["id"] = id,
            ["definitionId"] = definition,
            ["data"] = data ?? new JsonObject { ["repo"] = Path, ["repoEntity"] = Repo, ["claimSeq"] = definition == "probe-stub" ? 1 : null },
        }.ToJsonString();
        using var response = await host.Client.PostAsync("/v1/entities", new StringContent(body, Encoding.UTF8, "application/json"));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
    }

    private static async Task CreateRepo(HostFixture host) =>
        await Create(host, Repo, "hoshin-repo", new JsonObject { ["path"] = Path });

    private static async Task<string> Start(HostFixture host, string change) =>
        await host.Command(change, "start-" + change, "start", new JsonObject());

    private static Task<JsonObject> InState(HostFixture host, string id, string state) =>
        host.WaitFor(id, e => e["state"]!.GetValue<string>() == state, Wait);

    private static Task<JsonObject> Held(HostFixture host, string holder, params string[] queue) =>
        host.WaitFor(Repo, e => e["state"]!.GetValue<string>() == "held" && Holder(e) == holder && Queue(e).SequenceEqual(queue), Wait);

    private static string? Holder(JsonObject e) => e["data"]?["holder"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static string[] Queue(JsonObject e) => e["data"]?["queue"] is JsonArray a ? [.. a.Select(n => n!.GetValue<string>())] : [];

    [Fact]
    public async Task Free_repo_grants_the_first_claim()
    {
        await using var host = await Host();
        await Create(host, "change-a", "probe-change");

        Assert.Equal("applied", await Start(host, "change-a"));

        await InState(host, "change-a", "taskStart");
        await Held(host, "change-a");
    }

    [Fact]
    public async Task Second_claim_queues_and_is_granted_on_release()
    {
        await using var host = await Host();
        await Create(host, "change-a", "probe-change");
        await Create(host, "change-b", "probe-change");
        await Start(host, "change-a");
        await InState(host, "change-a", "taskStart");

        await Start(host, "change-b");
        await Held(host, "change-a", "change-b");
        Assert.Equal("awaitingRepos", (await host.Entity("change-b"))["state"]!.GetValue<string>());

        // A hold ends when the change leaves the holding states; entering draftDecision releases it.
        await host.Command("change-a", "drift-a", "drift", new JsonObject());

        await InState(host, "change-b", "taskStart");
        await Held(host, "change-b");
    }

    [Fact]
    public async Task Claim_landing_mid_grant_is_held_not_lost()
    {
        await using var host = await Host();
        await Create(host, "change-a", "probe-change");
        await Create(host, "change-b", "probe-change");

        await Task.WhenAll(Start(host, "change-a"), Start(host, "change-b"));

        // One claim wins the grant, the other waits in the queue exactly once, whichever order they landed in.
        var repo = await host.WaitFor(Repo, e => e["state"]!.GetValue<string>() == "held" && Holder(e) is not null && Queue(e).Length == 1, Wait);
        var holder = Holder(repo)!;
        var waiting = Queue(repo).Single();

        Assert.Equal(new[] { "change-a", "change-b" }, new[] { holder, waiting }.Order());
        await InState(host, holder, "taskStart");
        Assert.Equal("awaitingRepos", (await host.Entity(waiting))["state"]!.GetValue<string>());
    }

    [Fact]
    public async Task Holder_claiming_again_is_granted_again()
    {
        await using var host = await Host();
        await Create(host, "change-a", "probe-stub");
        await CreateRepo(host);
        await host.Command(Repo, "claim-1", "claim", Claimant("change-a"));
        await InState(host, "change-a", "taskStart");

        await host.Command(Repo, "claim-2", "claim", Claimant("change-a"));

        await InState(host, "change-a", "regranted");
        await Held(host, "change-a");
    }

    [Fact]
    public async Task Release_from_a_change_that_claimed_again_is_ignored()
    {
        await using var host = await Host();
        await Create(host, "change-a", "probe-stub");
        await CreateRepo(host);
        await host.Command(Repo, "claim-1", "claim", Claimant("change-a"));
        await InState(host, "change-a", "taskStart");

        // change-a is in a holding state (it claimed again): a late release must not free what it was just granted.
        await host.Command(Repo, "release-1", "release", new JsonObject { ["releaser"] = "change-a" });

        await Held(host, "change-a");
    }

    [Fact]
    public async Task Release_from_a_change_that_is_not_the_holder_is_ignored()
    {
        await using var host = await Host();
        await Create(host, "change-a", "probe-stub");
        await Create(host, "change-b", "probe-stub");
        await CreateRepo(host);
        await host.Command(Repo, "claim-1", "claim", Claimant("change-a"));
        await InState(host, "change-a", "taskStart");

        await host.Command(Repo, "release-1", "release", new JsonObject { ["releaser"] = "change-b" });

        await Held(host, "change-a");
    }

    [Fact]
    public async Task Leaked_hold_passes_to_the_next_claimant()
    {
        await using var host = await Host();
        await Create(host, "change-a", "probe-stub");
        await Create(host, "change-b", "probe-stub");
        await CreateRepo(host);
        await host.Command(Repo, "claim-a", "claim", Claimant("change-a"));
        await InState(host, "change-a", "taskStart");

        // change-a leaves the holding states without releasing (draftDecision here has no release activity).
        await host.Command("change-a", "drift-a", "drift", new JsonObject());
        await host.Command(Repo, "claim-b", "claim", Claimant("change-b"));

        await InState(host, "change-b", "taskStart");
        await Held(host, "change-b");
    }

    [Fact]
    public async Task Queued_change_that_drifts_back_leaves_the_queue()
    {
        await using var host = await Host();
        await Create(host, "change-a", "probe-change");
        await Create(host, "change-b", "probe-change");
        await Start(host, "change-a");
        await InState(host, "change-a", "taskStart");
        await Start(host, "change-b");
        await Held(host, "change-a", "change-b");

        await host.Command("change-b", "drift-b", "drift", new JsonObject());

        await InState(host, "change-b", "draftDecision");
        await Held(host, "change-a");
    }

    [Fact]
    public async Task Release_to_a_free_repo_is_done()
    {
        await using var host = await Host();
        await CreateRepo(host);

        Assert.Equal("dropped_unhandled", await host.Command(Repo, "release-1", "release", new JsonObject { ["releaser"] = "change-a" }));

        Assert.Equal("free", (await host.Entity(Repo))["state"]!.GetValue<string>());
    }

    [Fact]
    public async Task Release_repos_for_a_change_with_no_hold_or_no_repository_settles_quietly()
    {
        await using var host = await Host();
        await Create(host, "change-a", "probe-change");
        await Create(host, "change-b", "probe-change", new JsonObject { ["repo"] = "C:/work/Beta", ["repoEntity"] = "repo-beta" });
        await CreateRepo(host);

        // change-a never claimed (the repository is free); change-b names a repository entity that does not exist.
        await host.Command("change-a", "skip-a", "skip", new JsonObject());
        await host.Command("change-b", "skip-b", "skip", new JsonObject());

        var a = await host.WaitFor("change-a", e => e["status"]!.GetValue<string>() == "WaitingOnHuman", Wait);
        var b = await host.WaitFor("change-b", e => e["status"]!.GetValue<string>() == "WaitingOnHuman", Wait);
        Assert.Equal("draftDecision", a["state"]!.GetValue<string>());
        Assert.Equal("draftDecision", b["state"]!.GetValue<string>());
        Assert.Equal("free", (await host.Entity(Repo))["state"]!.GetValue<string>());
    }

    [Fact]
    public async Task Claim_repos_creates_the_repository_entity_once_and_a_reclaim_after_release_works()
    {
        await using var host = await Host();
        await Create(host, "change-a", "probe-change");
        await Start(host, "change-a");
        await InState(host, "change-a", "taskStart");
        Assert.Equal(Path, (await host.Entity(Repo))["data"]!["path"]!.GetValue<string>());

        await host.Command("change-a", "drift-a", "drift", new JsonObject());
        await host.WaitFor(Repo, e => e["state"]!.GetValue<string>() == "free", Wait);
        await host.Command("change-a", "again-a", "again", new JsonObject());

        await InState(host, "change-a", "taskStart");
        await Held(host, "change-a");
    }

    [Fact]
    public async Task The_claim_derives_the_repository_entity_from_the_repo_path_and_writes_it_back()
    {
        await using var host = await Host();
        await Create(host, "change-a", "probe-change", new JsonObject { ["repo"] = Path });

        await Start(host, "change-a");

        var change = await InState(host, "change-a", "taskStart");
        Assert.Equal(Repo, change["data"]!["repoEntity"]!.GetValue<string>());
        await Held(host, "change-a");
        await host.Command("change-a", "drift-a", "drift", new JsonObject());
        await host.WaitFor(Repo, e => e["state"]!.GetValue<string>() == "free", Wait);
    }

    [Fact]
    public async Task A_client_sent_repository_entity_that_differs_from_the_derived_one_is_refused()
    {
        await using var host = await Host();
        await Create(host, "change-a", "probe-change", new JsonObject { ["repo"] = Path, ["repoEntity"] = "repo-elsewhere" });

        await Start(host, "change-a");

        var change = await InState(host, "change-a", "errored");
        var error = change["data"]!["lastError"]!.GetValue<string>();
        Assert.Contains("repo-elsewhere", error, StringComparison.Ordinal);
        Assert.Contains(Repo, error, StringComparison.Ordinal);
        using var none = await host.Client.GetAsync("/v1/entities/repo-elsewhere");
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        using var noneEither = await host.Client.GetAsync("/v1/entities/" + Repo);
        Assert.Equal(HttpStatusCode.NotFound, noneEither.StatusCode);
    }

    [Theory]
    [InlineData("C:/Work/My Repo/", "repo-c--work-my-repo")]
    [InlineData(@"C:\Work\My_Repo", "repo-c--work-my-repo")]
    public void Repository_entity_id_is_the_lowercased_path_with_non_alphanumerics_as_dashes(string path, string expected)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(expected, Hoshin.Workflows.Steps.RepoLock.EntityId(path));
        }
    }

    [Fact]
    public async Task A_grant_for_an_older_claim_does_not_move_a_change_in_a_newer_entry()
    {
        await using var host = await Host();
        await Create(host, "change-a", "probe-stub");   // claimSeq 1: the claim of this awaitingRepos entry

        // A stale grant from an earlier entry (claim seq 0) is dropped; the current one is applied.
        Assert.Equal("dropped_unhandled", await host.Command("change-a", "stale-grant", "repos.granted", new JsonObject { ["grantFor"] = 0 }));
        Assert.Equal("awaitingRepos", (await host.Entity("change-a"))["state"]!.GetValue<string>());

        Assert.Equal("applied", await host.Command("change-a", "good-grant", "repos.granted", new JsonObject { ["grantFor"] = 1 }));
        await InState(host, "change-a", "taskStart");
    }

    [Fact]
    public async Task A_grant_landing_before_claim_repos_settles_is_held_then_taken()
    {
        await using var host = await Host();
        await Create(host, "change-s", "probe-slow");
        await Start(host, "change-s");

        // The claim activity is still running (claimSeq not written): the guard fails, so the grant is held, then replayed after the settle.
        var status = await host.Command("change-s", "early-grant", "repos.granted", new JsonObject { ["grantFor"] = 5 });

        Assert.Equal("applied", status);
        await InState(host, "change-s", "taskStart");
    }

    [Fact]
    public async Task A_queued_change_that_left_the_holding_states_without_releasing_is_skipped_at_hand_off()
    {
        await using var host = await Host();
        foreach (var c in new[] { "change-a", "change-b", "change-c" })
        {
            await Create(host, c, "probe-stub");
        }

        await CreateRepo(host);
        await host.Command(Repo, "claim-a", "claim", Claimant("change-a"));
        await InState(host, "change-a", "taskStart");
        await host.Command(Repo, "claim-b", "claim", Claimant("change-b"));
        await host.Command(Repo, "claim-c", "claim", Claimant("change-c"));
        await Held(host, "change-a", "change-b", "change-c");

        // change-b is a ghost: it left awaitingRepos with no release. Then the holder releases.
        await host.Command("change-b", "drift-b", "drift", new JsonObject());
        await host.Command("change-a", "drift-a", "drift", new JsonObject());
        await host.Command(Repo, "release-a", "release", new JsonObject { ["releaser"] = "change-a" });

        await InState(host, "change-c", "taskStart");
        await Held(host, "change-c");
    }

    [Fact]
    public async Task A_stale_claim_from_a_change_that_is_not_holding_is_ignored()
    {
        await using var host = await Host();
        await Create(host, "change-a", "probe-stub");
        await Create(host, "change-b", "probe-stub");
        await CreateRepo(host);
        await host.Command(Repo, "claim-a", "claim", Claimant("change-a"));
        await InState(host, "change-a", "taskStart");
        await host.Command("change-b", "drift-b", "drift", new JsonObject());

        await host.Command(Repo, "claim-b", "claim", Claimant("change-b"));

        await Held(host, "change-a");
    }
}
