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
    private const string Repo = "repo-alpha";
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
            ["awaitingRepos"] = With("claim-repos", ("repos.granted", "taskStart"), ("drift", "draftDecision"), ("step.error", "errored")),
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
            ["awaitingRepos"] = On(("repos.granted", "taskStart"), ("drift", "draftDecision")),
            ["taskStart"] = On(("drift", "draftDecision"), ("repos.granted", "regranted")),
            ["regranted"] = On(),
            ["draftDecision"] = On(("again", "awaitingRepos")),
        },
    }.ToJsonString();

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
        var host = await HostFixture.Start();
        await host.PublishDefinition(ActiveChange());
        await host.PublishDefinition(PassiveChange());
        return host;
    }

    private static async Task Create(HostFixture host, string id, string definition, JsonObject? data = null)
    {
        var body = new JsonObject
        {
            ["id"] = id,
            ["definitionId"] = definition,
            ["data"] = data ?? new JsonObject { ["repo"] = Path, ["repoEntity"] = Repo },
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
        await host.Command(Repo, "claim-1", "claim", new JsonObject { ["claimant"] = "change-a" });
        await InState(host, "change-a", "taskStart");

        await host.Command(Repo, "claim-2", "claim", new JsonObject { ["claimant"] = "change-a" });

        await InState(host, "change-a", "regranted");
        await Held(host, "change-a");
    }

    [Fact]
    public async Task Release_from_a_change_that_claimed_again_is_ignored()
    {
        await using var host = await Host();
        await Create(host, "change-a", "probe-stub");
        await CreateRepo(host);
        await host.Command(Repo, "claim-1", "claim", new JsonObject { ["claimant"] = "change-a" });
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
        await host.Command(Repo, "claim-1", "claim", new JsonObject { ["claimant"] = "change-a" });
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
        await host.Command(Repo, "claim-a", "claim", new JsonObject { ["claimant"] = "change-a" });
        await InState(host, "change-a", "taskStart");

        // change-a leaves the holding states without releasing (draftDecision here has no release activity).
        await host.Command("change-a", "drift-a", "drift", new JsonObject());
        await host.Command(Repo, "claim-b", "claim", new JsonObject { ["claimant"] = "change-b" });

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
}
