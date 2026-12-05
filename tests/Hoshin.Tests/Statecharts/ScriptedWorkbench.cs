using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hoshin.Tests.Unit;
using Hoshin.Workflows.Contracts;

namespace Hoshin.Tests.Statecharts;

/// <summary>A run request found by the Workbench: the entity that holds it and the state that entity is in.</summary>
internal sealed record PendingRun(string EntityId, string State, RunRequest Run);

/// <summary>
/// A scripted stand-in for the Kata Workbench. It finds pending runs with the design's one filtered list call, starts only a run that is still wanted
/// (the entity rests in the Kata step state of <c>run.step</c>) and that starts where it was requested (the branch's tip is <c>run.head</c>), puts the checkout on
/// <c>run.branch</c>, applies the edit its script holds for the step, writes the outcome to a file, and then posts <c>kata.done</c> with the run key as the command id.
/// It reads the run request and writes the outcome through the contract types, not through anything the host keeps inside.
/// </summary>
internal sealed class ScriptedWorkbench(HostFixture host)
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(120);
    private readonly Dictionary<string, WalkChange> _changes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _delivered = new(StringComparer.Ordinal);

    /// <summary>Teaches the script one change, by its entity id (the change name).</summary>
    public void Register(WalkChange change) => _changes[change.Name] = change;

    /// <summary>The path where the Workbench keeps the outcome of run <paramref name="key"/> until it is delivered.</summary>
    public string OutcomePath(string key, WalkChange change) => Path.Combine(change.World.OutcomeDir, key + ".json");

    /// <summary>
    /// The design's pending-run query for the track: <c>GET /v1/entities?type=hoshin-light&amp;status=waitingOnHuman&amp;filter=run.key != kata.key&amp;fields=run</c>.
    /// Every summary it returns, before the state check.
    /// </summary>
    public async Task<IReadOnlyList<JsonObject>> PendingSummaries()
    {
        var query = "/v1/entities?type=hoshin-light&status=waitingOnHuman&filter=" + Uri.EscapeDataString("run.key != kata.key") + "&fields=run";
        using var response = await host.Client.GetAsync(query);
        var text = await response.Content.ReadAsStringAsync();
        return response.IsSuccessStatusCode
            ? [.. JsonNode.Parse(text)!["items"]!.AsArray().Select(i => i!.AsObject())]
            : throw new InvalidOperationException($"Pending-run query -> {(int)response.StatusCode} {text}");
    }

    /// <summary>
    /// The runs to start. A summary whose state is not the Kata step state of its <c>run.step</c> is dropped: a request that timed out rests in
    /// <c>buildStuck</c> or <c>stopped</c> with its <c>run</c> still unmatched, and it must not be started.
    /// </summary>
    public async Task<IReadOnlyList<PendingRun>> Pending()
    {
        var runs = new List<PendingRun>();
        foreach (var summary in await PendingSummaries())
        {
            var state = summary["state"]!.GetValue<string>();
            var run = summary["data"]!["run"].Deserialize<RunRequest>(RunContract.Json)!;
            if (KataSteps.FromState(state) == run.Step)
            {
                runs.Add(new PendingRun(summary["id"]!.GetValue<string>(), state, run));
            }
        }

        return runs;
    }

    /// <summary>
    /// Starts one pending run: checks where the branch stands, discards what a dead run left in the checkout, puts the checkout on the branch,
    /// applies the scripted edit and writes the outcome. Returns false, having done nothing, when the branch's tip is not the request's head.
    /// </summary>
    public bool Start(PendingRun pending)
    {
        var (run, change) = (pending.Run, _changes[pending.EntityId]);
        if (TestGitFixture.Git(run.Repo, "rev-parse", $"refs/heads/{run.Branch}") != run.Head)
        {
            return false;
        }

        TestGitFixture.Git(run.Repo, "checkout", "-q", "-f", run.Branch);
        TestGitFixture.Git(run.Repo, "clean", "-fdq");
        Edit(change, run);
        var outcome = new KataOutcome(run.Key, 0, false, $"scripted {run.Step.ToWire()} run");
        File.WriteAllText(OutcomePath(run.Key, change), JsonSerializer.Serialize(outcome, RunContract.Json));
        return true;
    }

    /// <summary>Posts the kept outcome of <paramref name="key"/> as <c>kata.done</c>, waits for the receipt to settle, and marks the outcome delivered. Returns the receipt status.</summary>
    public async Task<string> Post(string entityId, string key)
    {
        var change = _changes[entityId];
        var kata = JsonNode.Parse(File.ReadAllText(OutcomePath(key, change)))!;
        var status = await host.Command(entityId, key, "kata.done", new JsonObject { ["kata"] = kata });
        if (status != "pending")
        {
            _delivered.Add(key);
        }

        return status;
    }

    /// <summary>Whether the outcome of <paramref name="key"/> was delivered, or found not to need delivering.</summary>
    public bool IsDelivered(string key) => _delivered.Contains(key);

    /// <summary>
    /// What the Workbench does on start for an outcome it kept: post it again only when the entity is settled in a Kata step state whose
    /// <c>run.key</c> is the outcome's key; otherwise mark it delivered without posting. Returns whether it posted.
    /// </summary>
    public async Task<bool> ReplayKept(string entityId, string key)
    {
        var entity = await host.Entity(entityId);
        var settled = entity["status"]!.GetValue<string>() == "WaitingOnHuman"
            && KataSteps.FromState(entity["state"]!.GetValue<string>()) is not null
            && entity["data"]?["run"]?["key"]?.GetValue<string>() == key;
        if (!settled)
        {
            _delivered.Add(key);
            return false;
        }

        await Post(entityId, key);
        return true;
    }

    /// <summary>
    /// Serves pending runs of <paramref name="entityId"/> one at a time until <paramref name="until"/> holds for the entity, and returns it. After each post it waits
    /// for the judge to finish, so the next run never starts while a judge is still reading the checkout.
    /// </summary>
    public async Task<JsonObject> Serve(string entityId, Func<JsonObject, bool> until, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? Wait);
        while (DateTime.UtcNow < deadline)
        {
            var entity = await host.Entity(entityId);
            if (until(entity))
            {
                return entity;
            }

            if ((await Pending()).FirstOrDefault(p => p.EntityId == entityId) is { } next && Start(next))
            {
                await Post(entityId, next.Run.Key);
                await AwaitJudge(entityId, next);
                continue;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException($"Entity {entityId} did not reach the expected state within the time allowed. Last seen: {(await host.Entity(entityId)).ToJsonString()}");
    }

    /// <summary>Waits until the judge that followed <paramref name="run"/> has raised its outcome, or the entity has left the states around the run.</summary>
    public async Task AwaitJudge(string entityId, PendingRun run) =>
        await host.WaitFor(
            entityId,
            e => e["data"]?["judgedKey"]?.GetValue<string>() == run.Run.Key
                || (!e["state"]!.GetValue<string>().StartsWith("judge", StringComparison.Ordinal) && e["state"]!.GetValue<string>() != run.State),
            Wait);

    private void Edit(WalkChange change, RunRequest run)
    {
        switch (run.Step)
        {
            case KataStep.Draft:
                foreach (var doc in new[] { "intent", "spec", "plan" })
                {
                    TestGitFixture.Write(Path.Combine(run.Repo, change.ChangeDir, doc + ".md"), change.Document(doc));
                }

                break;
            case KataStep.WriteTests:
                var test = TaskOf(change, run.Key);
                TestGitFixture.Write(Path.Combine(run.Repo, test.TestPath), test.TestSource);
                break;
            case KataStep.Implement:
                TestGitFixture.Write(Path.Combine(run.Repo, "src/Greeter.cs"), TaskOf(change, run.Key).Source);
                break;
            case KataStep.Review:
                var tip = TestGitFixture.Git(change.World.Product, "rev-parse", $"refs/heads/{change.Branch}");
                TestGitFixture.Write(
                    Path.Combine(run.Repo, change.ChangeDir, "build", "review.md"),
                    "```jsonc\n{ \"layout\": 2 }\n```\n\n# Review findings\n\n## Review 1\n\n```jsonc\n{ \"review\": 1, \"reviewed_at\": \"2026-12-04\", \"commits\": { \"app\": \"" + tip + "\" } }\n```\n");
                break;
            default:
                throw new NotSupportedException($"The script has no edit for a {run.Step.ToWire()} run: the walk's tasks carry no signatures.");
        }
    }

    /// <summary>The task a run belongs to, from the key's <c>entity-step-taskIndex-attempt-seq</c> shape.</summary>
    private static ScriptedTask TaskOf(WalkChange change, string key)
    {
        var parts = key.Split('-');
        return change.Tasks[int.Parse(parts[^3], CultureInfo.InvariantCulture)];
    }
}
