# Hoshin on Shokunin: light track Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A light-track change (`hoshin-light`) runs from draft to a published branch as a Shokunin v0.3.0 statechart entity, with every Kata run hosted by the real Kata Workbench, and passes the design's "First step" conditions on a real small fix.

**Architecture:** Two new projects in Hoshin.Net: `Hoshin.Workflows` (activity steps, briefs, the `hoshin-light` and `hoshin-repo` statecharts, the run-request contract) and `Hoshin.Host` (a loopback ASP.NET Core sidecar composed from Shokunin's v0.3.0 packages on the FileSystem store). The steps reuse `Hoshin.Workflow`'s stateless capability (document readers, `CrossChecker`, `RedClassifier`, `PlanPathRules`, `TestPathClassifier`, the git role interfaces, `AllowListedCommandRunner`), never its ledger-bound orchestrators. The Workbench (kata repository) starts the sidecar, finds pending run requests with one filtered list call, runs them, and reports `kata.done` through the command intake.

**Tech Stack:** .NET 10, xUnit, Shokunin v0.3.0 NuGet packages from the private GitHub Packages feed (`Shokunin.Workflows`, `Shokunin.Hosting`, `Shokunin.Hosting.AspNetCore`, `Shokunin.Hosting.Persistence.FileSystem`, `Shokunin.Auth.LocalToken`); Rust and the Tauri backend for the Workbench tasks in kata.

**Spec:** `docs/superpowers/specs/2026-12-02-shokunin-statechart-design.md` (revised for v0.3.0 on 2026-12-04). The prototype `prototypes/hoshin-on-shokunin/` is the reference implementation: read its `README.md` findings and `Poc.Steps/` before Tasks 3, 8 and 10 to 14.

## Scope

In: the light track for one product repository (draft, decision, repository hold, the per-task build loop, review, publish, done, stopped, abandoned), the repository lock, the Workbench as run host, and the acceptance run.

Out, each in a later plan: `hoshin-full`; the `fix` loop and `checks`/`baselineDecision` (in this plan `review.findings` and `review.high` both go to `stopped`, and `publish` runs the plan's own test commands only); multi-repository changes; the `scaffold`/`write-tests`/`plan-review` skill split and the skills-only plugin with `hoshin check`; deleting the old orchestration, the guard, `RedWorktree` and the moved parts of `kata-sdlc`. Until that deletion, only changes created as `hoshin-light` entities run on the new path; every other change keeps today's path.

## Global Constraints

- Shokunin packages are pinned to `0.3.0`, through one MSBuild property `ShokuninVersion` in `Directory.Build.props`.
- The feed is `https://nuget.pkg.github.com/satish-krishna/index.json`; `nuget.config` reads the token from `%SHOKUNIN_NUGET_TOKEN%` and never contains one.
- `Hoshin.Workflow` keeps its rule: it references only `Markdig` and `Gherkin` (`AGENTS.md` invariant 1). Shokunin is referenced by `Hoshin.Workflows` and `Hoshin.Host` only.
- `CONTRIBUTING.md` §3 to §6 apply to the new projects: constructor-injected interfaces with no `?? new` fallbacks, closed sets as enums or records, one owner per rule, tests first, the 90% changed-line coverage gate on `src/**`. `ArchitectureTests` scan all of `src/`, so new code is held to the baseline from its first commit.
- New tests go in `tests/Hoshin.Tests` under `Statecharts/`, so CI's existing test steps and coverage gate run them without new jobs.
- No git worktrees anywhere, in code or tests. The host never switches a product checkout; only the Workbench does.
- Entity ids, command ids and correlation keys are generated lowercase (NTFS folds case; design risk 4).
- Every activity is idempotent on its entity id, the task, and the start `HEAD` it reads from git: Shokunin launches activities at least once.
- The host binds to `127.0.0.1` only, with a per-launch local token.
- Markdown is US English with no hard wraps. Commits are Conventional Commits with a scope, ending with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Branches are `<type>/<kebab>`.
- A defect found in Shokunin's v0.3.0 runtime is fixed in Shokunin, not worked around here (design decision of 2026-12-03). The task that found it stops and reports.

## Review Focus

- **A command the current state handles arrives mid-activity.** v0.3.0 applies it at once and discards the activity's result. Expect the charts never to rely on holding such a command. Pinned by `ChartRulesTests.Working_states_handle_no_external_event` (Task 6) and `RepoLockTests.Release_from_a_change_that_claimed_again_is_ignored` (Task 10).
- **The host restarts while an entity waits in a Kata step with a deadline.** Expect the deadline to fire at its original time, not two hours after the restart. Pinned by `RuntimeContractTests.Deadline_survives_a_host_restart` (Task 4).
- **`kata.done` arrives twice, late, or for an older run.** Expect the change to move once, and a retried step to run, not be skipped by its predecessor's outcome. Pinned by `LightTrackWalkTests.Duplicate_and_stale_kata_done_move_the_change_once` and `Kept_outcome_for_a_timed_out_run_is_not_reposted_after_retry` (Task 15).
- **The plan is edited by hand after acceptance.** Expect the next Kata step's entry, before any run is requested, to send the change to `draftDecision` and release the repository. Pinned by `RequestRunStepTests.Drift_raises_changedAfterAccept_before_requesting_a_run` (Task 8) and `LightTrackWalkTests.Hand_edit_after_accept_returns_to_draftDecision` (Task 15).
- **A task's tests are already committed when the loop re-enters it** (after `buildStuck`). Expect it to resume at `implement`, with no second stubs commit. Pinned by `TaskStartStepTests.Committed_tests_resume_at_implement` (Task 11).

---

## Shared decisions

Every task reads this section. Names here are the contract between tasks.

**Files.**

| Path | Owner task | Responsibility |
| :--- | :--- | :--- |
| `nuget.config`, `Directory.Build.props` (`ShokuninVersion`) | 1 | Feed and version |
| `src/Hoshin.Workflows/Hoshin.Workflows.csproj` | 1 | References `Hoshin.Workflow`, `Shokunin.Workflows`, `Shokunin.Hosting` |
| `src/Hoshin.Host/Hoshin.Host.csproj`, `Program.cs`, `HoshinHostFactory.cs` | 1, 2, 15 | The sidecar |
| `src/Hoshin.Workflows/Activities/ActivityStep.cs`, `ActivityResult.cs`, `ActivityContext.cs` | 3 | Base for every activity |
| `src/Hoshin.Workflows/Activities/ActivityCatalog.cs` | 3 | One single-step workflow definition per activity, published on start |
| `src/Hoshin.Workflows/Definitions/hoshin-light.statechart.json`, `hoshin-repo.statechart.json`, `DefinitionPublisher` wrapper `TrackDefinitions.cs` | 6 | The charts |
| `src/Hoshin.Workflows/Contracts/run-request.schema.json`, `kata-outcome.schema.json`, `RunRequest.cs`, `KataOutcome.cs` | 8 | The contract with the Workbench |
| `src/Hoshin.Workflows/Git/ChangeGit.cs`, `Reconcile.cs` | 7 | Git reads and the drift check |
| `src/Hoshin.Workflows/Steps/*.cs` | 8 to 14 | One file per step |
| `src/Hoshin.Workflows/Briefs/RunBriefs.cs` | 8 | Briefs per Kata step |
| `src/Hoshin.Workflows/HoshinWorkflowsExtensions.cs` | 3, then each step task | `AddHoshinWorkflows(this IShokuninBuilder)` |
| `tests/Hoshin.Tests/Statecharts/**` | all | Tests; `HostFixture.cs` from Task 2 |

**Entity types and ids.** `hoshin-light` (a change; id = the change name, lowercase kebab) and `hoshin-repo` (a product repository; id = `repo-` plus the lowercased full path with every non-alphanumeric character replaced by `-`, as `Holding.RepoEntityId` in the prototype).

**`hoshin-light` data** (the chart's `dataSchema`; activities write these, transitions compute nothing):

| Field | Type | Written by |
| :--- | :--- | :--- |
| `system`, `masterRepo`, `changeDir`, `masterBranch` | string | creation (Workbench) |
| `repo`, `repoEntity`, `branch`, `base` | string | creation |
| `request`, `reviseNote`, `instructions` | string | creation, `draft.revise`, `build` payloads |
| `accepted` | `{ intent, spec, plan }` blob ids | `draft.accepted` payload |
| `taskIndex`, `taskCount`, `attempt`, `maxAttempts` | int | judges and `TaskStartStep`; `maxAttempts` at creation, default 3 |
| `task` | `{ id, hasSignatures, testsCommitted }` | `TaskStartStep` |
| `run` | `RunRequest` | `RequestRunStep` |
| `kata` | `KataOutcome` | `kata.done` payload |
| `problems` | string[] | judges |
| `lastError`, `stuckFrom` | string | judges, `step.error` |
| `prUrl` | string | `PublishStep` |

**Events** (activity outcomes unless marked *external*, which arrive through `POST /v1/entities/{id}/commands`):

- Draft half: `draft.drafted`, `draft.invalid`, `draft.accepted` *external*, `draft.revise` *external*, `draft.rejected` *external*, `draft.changedAfterAccept`.
- Hold: `repos.granted` *external, sent by the repository entity*; `claim`, `release` *external, sent to `hoshin-repo`*; repository outcomes `granted`, `queued`, `freed`, `handed`, `release.ignored`.
- Loop: `task.ready`, `scaffold.passed`, `scaffold.failed`, `red.observed`, `red.failed`, `task.passed`, `task.failed`, `task.blocked`, `task.restarted` *external*. (`task.overridden` is out of scope for this plan.)
- Kata: `kata.done` *external*, guarded `data.kata.key == data.run.key`; `<state>.timedOut` from each Kata step's deadline `"7.00:00:00"` (7 days: it catches an abandoned run, not a Workbench closed overnight; design, "Completion is not lost").
- After the loop: `review.clean`, `review.findings`, `review.high`, `publish.succeeded`, `publish.failed`, `build` *external*, `reopen` *external*, `abandon` *external*, `step.error`.

**States of `hoshin-light`.** `draft` (Kata, interactive), `judgeDraft`, `draftDecision` (entry: release), `awaitingRepos` (entry: claim), `taskStart`, `scaffold` (Kata), `judgeScaffold`, `writeTests` (Kata), `judgeRed`, `implement` (Kata), `judgeGreen`, `buildStuck`, `review` (Kata), `judgeReview`, `publish`, `done` (terminal, entry: release), `stopped` (entry: release), `abandoned` (terminal), `rejected` (terminal). Transitions are the design's "States" and "The build loop" diagrams with the light track's single draft, plus: `judgeDraft --draft.invalid--> draft`; `review.findings` and `review.high` go to `stopped`; `stopped --build--> awaitingRepos` guarded by `data.accepted.plan` (a change stopped before acceptance cannot be built); `stopped --reopen--> draft`; `stopped --abandon--> abandoned`; `draftDecision --draft.rejected--> rejected`; every `*.timedOut`, `task.blocked`, `step.error` goes to `buildStuck` from the loop and to `stopped` elsewhere, with `stuckFrom` written. `draft.changedAfterAccept` goes to `draftDecision` from every state from `awaitingRepos` through `publish` that runs an activity, because every Kata step entry and every judge reconciles first (design, "Git wins").

**Branches.** The product branch `branch` is created from `base` by `task-start` when it does not exist (by ref, `git branch <branch> <base>`; never a checkout). Draft and review runs work in `masterRepo` on `masterBranch`; scaffold, write-tests and implement runs work in `repo` on `branch`. Every step that commits first checks that the working tree it commits in is on the expected branch (`masterBranch` or `branch`) and raises `step.error` otherwise, as the prototype's judge did.

**Activity ids** (logical step names, also the single-step workflow ids): `request-run`, `judge-draft`, `claim-repos`, `release-repos`, `task-start`, `judge-scaffold`, `judge-red`, `judge-green`, `judge-review`, `publish`, `repo-grant`, `repo-queue`, `repo-release`. Each Kata step state uses `request-run`; the step it requests is the state's name, read from the entity's current state.

**Command ids between entities:** `claim-<repoEntity>-<change>-<seq>`, `release-<repoEntity>-<change>-<seq>`, `grant-<repoEntity>-<change>-<seq>`, where `seq` is the sender's launch epoch. One id per command; no retry loop. In process, `CommandStatus.Pending`, `InFlight` and `Deferred` (all wire `pending`) and `Applied` are accepted; `DroppedUnhandled` from a release means there was nothing to release.

---

## Part A: Hoshin.Net

### Task 1: Feed, version pin and the two projects

**Files:**
- Create: `nuget.config`, `src/Hoshin.Workflows/Hoshin.Workflows.csproj`, `src/Hoshin.Host/Hoshin.Host.csproj`, `src/Hoshin.Host/Program.cs` (empty `WebApplication` that runs), `tests/Hoshin.Tests/Statecharts/ProjectWiringTests.cs`
- Modify: `Directory.Build.props` (add `<ShokuninVersion>0.3.0</ShokuninVersion>`), `Hoshin.sln`, `tests/Hoshin.Tests/Hoshin.Tests.csproj` (reference both projects), `.github/workflows/ci.yml` (every job that restores gets `env: SHOKUNIN_NUGET_TOKEN: ${{ secrets.SHOKUNIN_NUGET_TOKEN }}`), `packaging/package.ps1` only if it packs every `src/` project (then exclude `Hoshin.Host`), `CONTRIBUTING.md` (one paragraph: the token every builder needs), `AGENTS.md` (invariant 2 gains one sentence: the activity steps in `Hoshin.Workflows` judge and commit work for the Shokunin statechart path, which does not run through the driver; invariant 1 is unchanged)

**Prerequisite the engineer does by hand:** create a classic PAT with `read:packages` and store it as the Hoshin.Net repository secret `SHOKUNIN_NUGET_TOKEN`, and set the same variable locally. The task's PR cannot pass CI without it.

**Interfaces:**
- Produces: the projects and the `ShokuninVersion` property every later task uses.

- [ ] **Step 1: Write the failing tests** in `ProjectWiringTests`:

```csharp
[Fact] public void Shokunin_is_pinned_once_to_0_3_0()
// Directory.Build.props defines ShokuninVersion = 0.3.0; every PackageReference whose Include starts with "Shokunin." in src/**/*.csproj has Version="$(ShokuninVersion)".

[Fact] public void Hoshin_Workflow_still_references_only_Markdig_and_Gherkin()
// Hoshin.Workflow.csproj PackageReferences are exactly {Gherkin, Markdig}.

[Fact] public void Workflows_assembly_does_not_reference_the_cli_or_agents()
// typeof(Hoshin.Workflows.HoshinWorkflowsExtensions).Assembly.GetReferencedAssemblies() has no Hoshin.Cli and no Hoshin.Agents.

[Fact] public void Nuget_config_carries_no_token()
// nuget.config's ClearTextPassword value is exactly "%SHOKUNIN_NUGET_TOKEN%".
```

- [ ] **Step 2: Run** `dotnet test tests/Hoshin.Tests/Hoshin.Tests.csproj --filter "FullyQualifiedName~Statecharts.ProjectWiringTests"`. Expected: build failure (projects missing).
- [ ] **Step 3: Create** the projects and config. `Hoshin.Workflows` gets an empty `public static class HoshinWorkflowsExtensions`. `Hoshin.Host` is `IsPackable=false`.
- [ ] **Step 4: Run** the same filter, then `dotnet build Hoshin.sln -p:TreatWarningsAsErrors=true`. Expected: PASS, 0 warnings.
- [ ] **Step 5: Commit** `build(statecharts): reference Shokunin 0.3.0 from Hoshin.Workflows and Hoshin.Host`.

### Task 2: The sidecar host and a test fixture

**Files:**
- Create: `src/Hoshin.Host/HoshinHostFactory.cs`, `src/Hoshin.Host/HoshinHostOptions.cs`, `tests/Hoshin.Tests/Statecharts/HostFixture.cs`, `tests/Hoshin.Tests/Statecharts/HostTests.cs`
- Modify: `src/Hoshin.Host/Program.cs`

**Interfaces:**
- Consumes: Task 1's projects.
- Produces:
  - `public sealed record HoshinHostOptions(string StoreRoot, string Token, int Port);`
  - `public static class HoshinHostFactory { public static Task<WebApplication> Build(HoshinHostOptions options, Action<IShokuninBuilder>? extra = null); }` composes `AddShokuninWeb` with `UseFileSystemPersistence(StoreRoot)`, `UseLocalTokenAuth(Token, actor: "user:workbench")`, `AddHoshinWorkflows()`, and `extra` (tests register probe steps through it); URL `http://127.0.0.1:{Port}`; calls `InitializeShokuninSchemaAsync`. `Program.cs` reads `Hoshin:StoreRoot`, `Hoshin:Port` and the token from the `HOSHIN_HOST_TOKEN` environment variable, and exits with code 2 and a message on stderr when any is missing. Keep `Program.cs` to option parsing plus one call into `HoshinHostFactory`, so the changed-line coverage gate is met by the factory's tests.
  - `HostFixture : IAsyncDisposable` in tests: `static Task<HostFixture> Start(string? storeRoot = null, Action<IShokuninBuilder>? extra = null)`, `HttpClient Client` (authorized), `string StoreRoot`, `Task Restart()` (stops and starts on the same store and port), `Task<JsonObject> Entity(string id)`, `Task<string> Command(string entityId, string commandId, string evt, JsonObject payload)` returning the wire status, `Task<JsonObject> WaitFor(string id, Func<JsonObject,bool> until, TimeSpan timeout)`, `Task PublishDefinition(string json)`. Free port from a `TcpListener` on port 0. A second mode, `HostFixture.StartProcess(...)`, runs `Hoshin.Host.dll` as a child process with the same API plus `Task Kill()` (process tree kill, no graceful shutdown), for the crash tests in Task 15.

- [ ] **Step 1: Write the failing tests** in `HostTests`:

```csharp
[Fact] public async Task Anonymous_request_is_refused()        // GET /v1/entities without token -> 401
[Fact] public async Task Token_request_lists_entities()        // with token -> 200, empty items
[Fact] public async Task Store_survives_a_restart()             // publish a one-state chart, create an entity, Restart(), Entity(id) still there
[Fact] public async Task Program_exits_2_without_a_token()     // run Hoshin.Host.dll via `dotnet` with no HOSHIN_HOST_TOKEN: exit code 2
```

- [ ] **Step 2: Run** `--filter "FullyQualifiedName~Statecharts.HostTests"`. Expected: FAIL (`HoshinHostFactory` missing).
- [ ] **Step 3: Implement** `HoshinHostFactory.Build` and `Program.cs`.
- [ ] **Step 4: Run** the filter. Expected: PASS.
- [ ] **Step 5: Commit** `feat(host): compose the Hoshin sidecar on Shokunin's FileSystem store`.

### Task 3: The activity base and the activity catalog

**Files:**
- Create: `src/Hoshin.Workflows/Activities/ActivityStep.cs`, `ActivityResult.cs`, `ActivityContext.cs`, `ActivityCatalog.cs`, `tests/Hoshin.Tests/Statecharts/ActivityStepTests.cs`
- Modify: `src/Hoshin.Workflows/HoshinWorkflowsExtensions.cs`

**Interfaces:**
- Consumes: `HostFixture` (Task 2).
- Produces:
  - `public sealed record ActivityResult(string? Event, JsonObject? Payload)` with `static ActivityResult Raise(string evt, JsonObject? payload = null)` and `static ActivityResult Settle(JsonObject? payload = null)`.
  - `public sealed class ActivityContext { string EntityId; long Seq; string State; JsonObject Data; string Str(string); string? OptStr(string); int Int(string, int fallback = 0); JsonObject? Obj(string); }`
  - `public abstract class ActivityStep { protected abstract Task<ActivityResult> Run(ActivityContext ctx, CancellationToken ct); }` deriving from Shokunin's step base. The launch seed holds only `entityId` and `data`: `Seq` comes from `ctx.Workflow.Reference` through `ActivityConventions.TryParseReference`, and `State` from `IEntityStore.Load(entityId)` (the state the activity was launched for, since the activity runs before any later transition can be applied to it, except a handled external command, whose result the epoch gate discards anyway). A thrown exception is logged and becomes `Raise("step.error", { lastError = "<Type>: <message>", stuckFrom = <state> })`, as `PocStep` does, so an entity never goes `Failed`; the log call also satisfies `ArchitectureTests`' silent-catch rule. `Settle` completes with no event (absent or JSON null), which v0.3.0 turns into `activity.settled`.
  - `ActivityCatalog.Register(IShokuninBuilder b, string id, Type step)` records the pair, calls `b.AddStep(id, step)`, and publishes a single-step workflow definition with that id on host start when the catalog does not already hold it. `AddHoshinWorkflows()` calls it for every activity id in "Shared decisions" as their tasks add them.
- Decision the implementer must not change: build on Shokunin's `SchemaStep<TInput,TOutput>` with output merged at the root. If the catalog loader refuses that shape, stop and report it as a Shokunin defect; do not fall back to the prototype's hand registration.

- [ ] **Step 1: Write the failing tests.** Each publishes a probe chart (`probe` entity type, states `a` with activity `probe-settle` or `probe-raise`, `b`) and registers probe steps through `extra`:

```csharp
[Fact] public async Task Settle_merges_payload_and_rests_waiting()
// probe-settle returns Settle({ "mark": 1 }); entity stays in "a", status "waitingOnHuman", data.mark == 1, and after Restart() the activity has not run again (probe counter file still 1).

[Fact] public async Task Raise_moves_the_entity()
// probe-raise returns Raise("go", { "mark": 2 }); entity in "b", data.mark == 2.

[Fact] public async Task Exception_becomes_step_error()
// probe-throw throws InvalidOperationException("boom"); chart routes step.error to "b"; data.lastError == "InvalidOperationException: boom", data.stuckFrom == "a".

[Fact] public async Task Activity_workflows_survive_restart_without_republishing()
// Restart(); creating a new probe entity still runs probe-settle.
```

- [ ] **Step 2: Run** `--filter "FullyQualifiedName~Statecharts.ActivityStepTests"`. Expected: FAIL.
- [ ] **Step 3: Implement** the four types and the catalog.
- [ ] **Step 4: Run** the filter. Expected: PASS.
- [ ] **Step 5: Commit** `feat(statecharts): add the activity base and publish activity workflows to the catalog`.

### Task 4: Runtime contract tests for v0.3.0

The charts depend on five runtime behaviors (design, "What Hoshin needs from Shokunin's runtime", and its two notes). These tests pin each on the FileSystem host, so a regression in a later Shokunin version fails here, not in a stuck change. They test the dependency, so no production code is expected; if one fails, stop and report it (Global Constraints).

**Files:**
- Create: `tests/Hoshin.Tests/Statecharts/RuntimeContractTests.cs`, probe charts under `tests/Hoshin.Tests/Statecharts/Probes/*.statechart.json` (copied to output)

**Interfaces:**
- Consumes: `HostFixture`, `ActivityStep`.

- [ ] **Step 1: Write the tests:**

```csharp
[Fact] public async Task Deadline_survives_a_host_restart()
// state "wait" with deadline after "00:00:06" emit "wait.timedOut" -> "late"; Restart() at ~2 s; entity reaches "late" between 5 s and 12 s after entering "wait" (not 6 s after the restart).

[Fact] public async Task Overdue_deadline_fires_on_start()
// deadline "00:00:03"; stop host for 5 s; on start the entity reaches "late" within 3 s.

[Fact] public async Task Deadline_is_kept_when_the_state_activity_settles()
// state with activity probe-settle and deadline "00:00:04": reaches "late" in 3-8 s.

[Fact] public async Task Terminal_state_runs_its_activity_then_closes()
// terminal "end" with activity probe-settle writing mark: status "completed", closedAt set, data.mark == 1.

[Fact] public async Task Unhandled_command_mid_activity_is_pending_then_applied()
// state "busy" (activity sleeps 2 s then Raise("ok") -> "idle"; no transition for "poke"); "idle" handles "poke" -> "poked". Command "poke" while busy returns "pending"; GET /v1/commands/{id} later reads "applied"; entity ends in "poked".

[Fact] public async Task Guard_failing_command_mid_activity_is_held_then_dropped()
// "busy" handles "poke" only when data.key == 'x'; activity settles with key 'y'. Command returns "pending", ends "dropped_unhandled".

[Fact] public async Task Handled_command_mid_activity_is_applied_at_once()
// "busy" handles "poke" -> "poked"; activity sleeps 2 s then Settle({mark:1}). Command returns "applied" at once; entity in "poked"; data has no "mark" after 4 s.

[Fact] public async Task Self_transition_reruns_the_entry_activity()
// "loop" handles "again" -> "loop"; activity increments a counter file; two commands -> counter == 3.

[Fact] public async Task Activity_prefixed_events_are_refused_at_intake()
// command event "activity.settled" -> HTTP 400.

[Fact] public async Task List_filter_and_fields_find_pending_runs()
// three entities, data { run: {key:'a'}, kata: {key:'a'} }, { run:{key:'b'} }, { run:{key:'c'}, kata:{key:'x'} };
// GET /v1/entities?type=probe&status=waitingOnHuman&filter=run.key != kata.key&fields=run returns exactly the 2nd and 3rd, each summary's data.run.key present and no other data field.
```

- [ ] **Step 2: Run** `--filter "FullyQualifiedName~Statecharts.RuntimeContractTests"`. Expected: PASS. A failure is a Shokunin defect: record the test name and output in the PR and stop.
- [ ] **Step 3: Commit** `test(statecharts): pin the Shokunin v0.3.0 runtime contract Hoshin relies on`.

### Task 5: Plan task signatures

The loop skips `scaffold` for a task with no signatures (design, "The build loop"). The plan format gains them.

**Files:**
- Modify: `src/Hoshin.Workflow/Documents/Schemas/plan-task.schema.json` (optional `signatures`: array of non-empty strings), `src/Hoshin.Workflow/Documents/DocumentModels.cs` (`ParsedTask` gains `List<string> Signatures`, empty when absent; `PlanReadResult` writes it), `src/Hoshin.Workflow/Documents/PlanReader.cs`, `docs/GRAMMAR.md`, `skills/plan/procedure.md` and `skills/fix/procedure.md` (one paragraph: list each public type or member the task adds or changes, as it will be declared; leave the list out when the task changes only bodies)
- Test: `tests/Hoshin.Tests/Unit/PlanSignaturesTests.cs`

**Interfaces:**
- Produces: `ParsedTask.Signatures` (used by Task 11).

- [ ] **Step 1: Write the failing tests:** `Task_without_signatures_reads_as_empty`, `Task_signatures_are_read_in_order` (two entries, exact strings), `Empty_signature_string_is_a_problem` (problem text contains `signatures`), and extend the existing skills lint run (`AuthoringAndReviewHookTests.AllSkills_PassStrictLint_NoYamlNoCliNoHarnessToolNames`) in the verification.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~PlanSignaturesTests"`. Expected: FAIL.
- [ ] **Step 3: Implement** the schema, model and reader change and the two paragraphs.
- [ ] **Step 4: Run** `--filter "FullyQualifiedName~PlanSignaturesTests|FullyQualifiedName~AuthoringAndReviewHookTests|FullyQualifiedName~DocumentReaderTests"`. Expected: PASS.
- [ ] **Step 5: Commit** `feat(plan): let plan tasks declare the signatures their scaffold step writes`.

### Task 6: The two charts and their rules

**Files:**
- Create: `src/Hoshin.Workflows/Definitions/hoshin-light.statechart.json`, `hoshin-repo.statechart.json` (embedded resources), `src/Hoshin.Workflows/Definitions/TrackDefinitions.cs`, `tests/Hoshin.Tests/Statecharts/ChartRulesTests.cs`

**Interfaces:**
- Consumes: "Shared decisions" (states, events, data, activity ids).
- Produces: `TrackDefinitions.All` (`IReadOnlyList<(string EntityType, string Json)>`), published on host start by `AddHoshinWorkflows()` when the catalog lacks that version.

- [ ] **Step 1: Write the failing tests.** They read the embedded JSON:

```csharp
[Fact] public void Both_charts_publish_to_the_host()                    // HostFixture: publish both, no error
[Fact] public void Every_state_is_reachable_and_every_target_exists()
[Fact] public void Kata_step_states_wait_only_on_guarded_kata_done()
// draft, scaffold, writeTests, implement, review: activity "request-run"; only external event "kata.done" with when == "data.kata.key == data.run.key"; a deadline "7.00:00:00" emitting "<state>.timedOut".
[Fact] public void Working_states_handle_no_external_event()
// in hoshin-repo, granting/queueing/releasing handle only their activity outcomes; free and held have no activity.
// in hoshin-light, judge and task-start states handle only activity outcomes and step.error.
[Fact] public void Release_runs_on_entry_to_done_stopped_and_draftDecision()
[Fact] public void Holding_states_are_the_ones_the_repo_lock_checks()
// the set of hoshin-light states from awaitingRepos through publish, plus buildStuck, equals HoldingStates.Light (Task 10 reads the same constant).
[Fact] public void Build_from_stopped_requires_an_accepted_plan()     // stopped's "build" guard reads data.accepted.plan; "reopen" goes to draft
[Fact] public void Every_activity_state_after_acceptance_routes_drift_to_draftDecision()
[Fact] public void Accept_requires_all_three_blob_ids()
// draft.accepted's guard requires accepted.intent, accepted.spec and accepted.plan in the payload-merged data.
```

- [ ] **Step 2: Run** `--filter "FullyQualifiedName~Statecharts.ChartRulesTests"`. Expected: FAIL.
- [ ] **Step 3: Write** the two charts and `TrackDefinitions`, plus `public static class HoldingStates { public static readonly IReadOnlySet<string> Light; }`.
- [ ] **Step 4: Run** the filter. Expected: PASS.
- [ ] **Step 5: Commit** `feat(statecharts): define the hoshin-light and hoshin-repo charts`.

### Task 7: Change git reads and the drift check

**Files:**
- Create: `src/Hoshin.Workflows/Git/ChangeGit.cs`, `src/Hoshin.Workflows/Git/Reconcile.cs`, `tests/Hoshin.Tests/Statecharts/ReconcileTests.cs`
- Modify: `src/Hoshin.Workflow/Git/GitRoles.cs` and its process-backed implementation (one branch-creation method)

**Interfaces:**
- Consumes: `IGitQuery`, `IGitStatus`, `IGitCommitter` from `Hoshin.Workflow.Git` (their existing process-backed implementations, through constructor injection).
- Produces:
  - `public sealed class ChangeGit(IGitQuery query, IGitStatus status, IGitCommitter committer)` with `string? BlobAt(string repo, string rev, string path)` (`rev:path` blob id, `null` when absent), `string? Tip(string repo, string branch)`, `IReadOnlyList<string> ChangedFiles(string repo, string from, string to)`, `GitCommitOutcome Commit(string repo, string expectedBranch, IReadOnlyList<string> paths, IReadOnlyList<string> paragraphs)` (refuses, with a problem naming both branches, when the working tree is not on `expectedBranch`), `string? CurrentBranch(string repo)`, and `void EnsureBranch(string repo, string branch, string fromRef)` (`git branch <branch> <fromRef>` when the branch is missing; no checkout). The existing git roles have no branch-creation call, so add the smallest one to `Hoshin.Workflow.Git` (a new role method with a process-backed implementation and a test) rather than shelling out from `Hoshin.Workflows`. Every read is by ref; nothing here switches a checkout.
  - `public sealed class Reconcile(ChangeGit git)` with `string? DriftEvent(ActivityContext ctx)` returning `"draft.changedAfterAccept"` when any of `accepted.intent|spec|plan` differs from `BlobAt(masterRepo, masterBranch, changeDir + "/<doc>.md")`, else `null`. Before acceptance (no `accepted`), always `null`.

- [ ] **Step 1: Write the failing tests** on real temporary repositories (`TestWorkspaceHelper`): `No_drift_when_blobs_match`, `Hand_edit_after_accept_is_drift` (commit an edit to `plan.md` on `masterBranch`: event `draft.changedAfterAccept`), `Uncommitted_edit_is_not_drift` (git wins means committed facts), `Reads_do_not_switch_the_checkout` (checkout on another branch before and after: unchanged), `EnsureBranch_creates_a_missing_branch_without_checkout`, `Commit_refuses_the_wrong_branch`.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~Statecharts.ReconcileTests"`. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** the filter. Expected: PASS.
- [ ] **Step 5: Commit** `feat(statecharts): reconcile accepted documents with git by blob id`.

### Task 8: The run-request contract and the Kata step entry

**Files:**
- Create: `src/Hoshin.Workflows/Contracts/run-request.schema.json`, `kata-outcome.schema.json` (embedded), `RunRequest.cs`, `KataOutcome.cs`, `src/Hoshin.Workflows/Briefs/RunBriefs.cs`, `src/Hoshin.Workflows/Steps/RequestRunStep.cs`, `tests/Hoshin.Tests/Statecharts/RequestRunStepTests.cs`, `tests/Hoshin.Tests/Statecharts/ContractFixtures/run-request.json`, `kata-outcome.json` (golden files kata's contract test copies)

**Interfaces:**
- Consumes: `ActivityStep`, `Reconcile`, `ChangeGit`, `ParsedTask` via `PlanReader`.
- Produces:
  - `public sealed record RunRequest(string Key, KataStep Step, string Repo, string Branch, string Head, string Skill, string Brief, IReadOnlyList<string> DenyPaths, bool Interactive);` with `public enum KataStep { Draft, Scaffold, WriteTests, Implement, Review }` (wire: camelCase string).
  - `public sealed record KataOutcome(string Key, int ExitCode, bool Asked, string? Summary);`
  - `RequestRunStep` (activity `request-run`): first `Reconcile.DriftEvent`; on drift `Raise` it. Otherwise `Settle({ run = RunRequest })` with `Key = $"{entity}-{step}-{taskIndex}-{attempt}-{seq}".ToLowerInvariant()`; `Repo`/`Branch` = `masterRepo`/`masterBranch` for `draft` and `review`, and `repo`/`branch` for the three build steps; `Head = Tip(Repo, Branch)`; a missing tip is `step.error`, never a null `Head`; `Interactive` true only for `draft`, `Skill` = `fix` for draft, `scaffold`/`write-tests`/`implement`/`review` otherwise (until the skill split lands, `scaffold` and `write-tests` map to `implement` with the brief naming the step), `DenyPaths` as the prototype's briefs: scaffold denies the task's test files, write-tests the task's production files, implement the task's test files and every test file of earlier tasks.
  - `RunBriefs.For(KataStep step, ActivityContext ctx, ParsedTask? task) : string`, ported from the prototype's `RequestRunSteps.cs` briefs and today's `WorkflowBriefs`, without any "never commit" or permission text (the run-spec owns what is allowed; design "Skills").

- [ ] **Step 1: Write the failing tests:**

```csharp
[Fact] public async Task Request_settles_with_a_lowercase_key_and_the_branch_tip()
[Fact] public async Task Drift_raises_changedAfterAccept_before_requesting_a_run()   // no run written
[Fact] public async Task Only_draft_may_ask()
[Fact] public async Task Draft_and_review_run_in_the_master_repository()   // Repo == masterRepo, Branch == masterBranch
[Fact] public async Task Build_steps_run_on_the_change_branch()
[Fact] public async Task Implement_denies_this_and_earlier_tasks_test_files()
[Fact] public async Task Relaunch_with_the_same_seq_writes_the_same_request()          // idempotent
[Fact] public void Request_and_outcome_match_their_schemas_and_golden_files()
[Fact] public void Briefs_carry_no_permission_rules()   // no "never commit", "push", "deny" in any brief
```

- [ ] **Step 2: Run** `--filter "FullyQualifiedName~Statecharts.RequestRunStepTests"`. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** the filter. Expected: PASS.
- [ ] **Step 5: Commit** `feat(statecharts): request Kata runs from the entry of each Kata step`.

### Task 9: Judging and committing the draft

**Files:**
- Create: `src/Hoshin.Workflows/Steps/JudgeDraftStep.cs`, `tests/Hoshin.Tests/Statecharts/JudgeDraftStepTests.cs`

**Interfaces:**
- Consumes: `IntentReader`, `SpecReader`, `PlanReader`, `CrossChecker`, `PlanBaseCheck`, `ChangeGit`.
- Produces: activity `judge-draft`. Reads the three documents from the master working tree's `changeDir`, validates them with the readers and `CrossChecker` (the checks `DocumentCommitter.CommitDocument` runs, minus ledger writes), and on success commits them on `masterBranch` in one commit `docs(<change>): draft intent, spec and plan`, then `Raise("draft.drafted", { problems = [] })`. Problems give `Raise("draft.invalid", { problems })` and no commit. A run whose `kata.asked` is true is allowed (draft may ask). Idempotent: when the committed blobs already equal the working files, no new commit.

- [ ] **Step 1: Write the failing tests:** `Valid_draft_is_committed_once` (run twice: one commit), `Master_checkout_on_another_branch_is_step_error`, `Invalid_plan_reports_problems_and_commits_nothing`, `Cross_check_failure_is_a_problem` (a scenario id the plan covers but the spec lacks), `Only_the_three_documents_are_committed` (a stray file in `changeDir` stays uncommitted and is reported).
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~Statecharts.JudgeDraftStepTests"`. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run.** Expected: PASS.
- [ ] **Step 5: Commit** `feat(statecharts): judge and commit the light-track draft`.

### Task 10: The repository lock

**Files:**
- Create: `src/Hoshin.Workflows/Steps/ClaimReposStep.cs`, `ReleaseReposStep.cs`, `RepoGrantStep.cs`, `RepoQueueStep.cs`, `RepoReleaseStep.cs`, `src/Hoshin.Workflows/Steps/EntityCommands.cs`, `tests/Hoshin.Tests/Statecharts/RepoLockTests.cs`

**Interfaces:**
- Consumes: `CommandSubmitter` and `IEntityStore` from Shokunin (scoped, resolved per call through `IServiceScopeFactory`), `HoldingStates.Light`.
- Produces:
  - `public sealed class EntityCommands` with `Task<CommandStatus> Submit(string commandId, string entityId, string evt, JsonObject? payload)` (lowercases the id; throws on refusal; returns `Pending`, `InFlight`, `Deferred`, `Applied` or `DroppedUnhandled` as accepted outcomes, per "Shared decisions") and `string? StateOf(string entityId)`.
  - Activities `claim-repos` (settles after submitting `claim`; the change waits for `repos.granted`), `release-repos` (settles; `dropped_unhandled` is fine), `repo-grant`, `repo-queue`, `repo-release` with the prototype's logic plus the design's two checks: the leaked-hold backstop on claim, and "Late releases": `repo-release` returns `release.ignored` when the releaser is not the holder or `StateOf(releaser)` is in `HoldingStates.Light`.
  - No retry loops: one command per id (design, "Commands between entities").

- [ ] **Step 1: Write the failing tests** on the host with both charts published and stub change entities on a probe chart whose states are named like `hoshin-light`'s:

```csharp
[Fact] public async Task Free_repo_grants_the_first_claim()
[Fact] public async Task Second_claim_queues_and_is_granted_on_release()
[Fact] public async Task Claim_landing_mid_grant_is_held_not_lost()          // two claims within 50 ms: both end granted or queued; queue has no duplicate
[Fact] public async Task Holder_claiming_again_is_granted_again()
[Fact] public async Task Release_from_a_change_that_claimed_again_is_ignored() // holder in awaitingRepos sends a release: still held
[Fact] public async Task Leaked_hold_passes_to_the_next_claimant()           // holder entity in "draftDecision" (not holding)
[Fact] public async Task Release_to_a_free_repo_is_done()                    // dropped_unhandled, no exception
```

- [ ] **Step 2: Run** `--filter "FullyQualifiedName~Statecharts.RepoLockTests"`. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run.** Expected: PASS.
- [ ] **Step 5: Commit** `feat(statecharts): hold one change per product repository`.

### Task 11: Task start and the scaffold judge

**Files:**
- Create: `src/Hoshin.Workflows/Steps/TaskStartStep.cs`, `JudgeScaffoldStep.cs`, `src/Hoshin.Workflows/Steps/TaskCommits.cs`, `tests/Hoshin.Tests/Statecharts/TaskStartStepTests.cs`, `JudgeScaffoldStepTests.cs`

**Interfaces:**
- Consumes: `PlanReader` (plan read at `masterBranch` by ref), `ParsedTask.Signatures`, `ChangeGit`, `AllowListedCommandRunner`, `Reconcile`.
- Produces:
  - `TaskCommits`: the commit subjects and trailers that mark a task's steps (`Hoshin-Task: <id>` and `Hoshin-Step: stubs|test|work`), and `bool Has(string repo, string branch, string base, string taskId, string step)` reading `IGitQuery.CommitsWithTrailer`. Every judge uses it for idempotency.
  - Every judge in Tasks 11 to 14 runs `Reconcile.DriftEvent` first and raises `draft.changedAfterAccept` on drift, before reading or committing anything.
  - `task-start`: drift check first; `EnsureBranch(repo, branch, base)`; then `Raise("task.ready", { task = { id, hasSignatures, testsCommitted }, taskCount, attempt = 0 })`. Writing 0 every time is correct: `task-start` is entered from `awaitingRepos`, `buildStuck` or `judgeGreen`'s `task.passed`, and each of those starts a task's attempts afresh (`judgeGreen`'s retry goes straight to `implement`). The chart routes on `data.task.*`; `judgeGreen`'s guards compare `taskIndex` with `taskCount`.
  - `judge-scaffold`: changed files since `run.head` are within the task's `Creates`/`Updates` production paths (`PlanPathRules`), the task's `compile` command (or its test command's build) succeeds, and every added member body only throws. The body check is C# only, a text check on the diff's added lines inside new member bodies (no Roslyn); a task in any other language raises `scaffold.failed` with "scaffold check supports C# only", per the design's warning. Commits `chore(<task id>): add stubs` with trailers and raises `scaffold.passed`. Already committed: `scaffold.passed` without running.

- [ ] **Step 1: Write the failing tests:** `No_signatures_starts_at_writeTests`, `Signatures_start_at_scaffold`, `Committed_tests_resume_at_implement`, `Task_start_always_resets_attempt`, `Missing_change_branch_is_created_from_base`, `Drift_at_task_start_raises_changedAfterAccept`, `Drift_at_judge_scaffold_raises_changedAfterAccept`, `Scaffold_touching_a_test_file_fails`, `Scaffold_with_logic_in_a_body_fails`, `Scaffold_is_committed_once`.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~Statecharts.TaskStartStepTests|FullyQualifiedName~Statecharts.JudgeScaffoldStepTests"`. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run.** Expected: PASS.
- [ ] **Step 5: Commit** `feat(statecharts): start each task where git says it stands and judge its stubs`.

### Task 12: The Red judge

**Files:**
- Create: `src/Hoshin.Workflows/Steps/JudgeRedStep.cs`, `tests/Hoshin.Tests/Statecharts/JudgeRedStepTests.cs`

**Interfaces:**
- Consumes: `TestPathClassifier`, `RedClassifier.Classify`, `AllowListedCommandRunner`, `TaskCommits`, `ChangeGit`.
- Produces: activity `judge-red`. Changed files since `run.head` are test paths only; the task's test command runs in the product checkout (no worktree); `RedClassifier` must classify a runtime failure as valid Red (a compile failure is `red.failed`). Commits `test(<task>): ...` with trailers and raises `red.observed`; otherwise `red.failed` with `problems`. `kata.asked` true on a non-interactive step raises `task.blocked`.

- [ ] **Step 1: Write the failing tests** on a small .NET fixture repository (reuse the conformance fixtures' tiny xUnit project if one fits, otherwise add `tests/Hoshin.Tests/Fixtures/statecharts/textkit/`): `Drift_raises_changedAfterAccept_and_commits_nothing`, `Checkout_on_another_branch_is_step_error`, `Failing_tests_are_Red_and_committed`, `Compile_error_is_not_Red`, `Passing_tests_are_not_Red`, `Production_edit_in_test_step_fails`, `Asking_in_a_non_interactive_step_blocks_the_task`, `Red_is_committed_once`.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~Statecharts.JudgeRedStepTests"`. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run.** Expected: PASS.
- [ ] **Step 5: Commit** `feat(statecharts): observe Red in place and commit the task's tests`.

### Task 13: The Green judge

**Files:**
- Create: `src/Hoshin.Workflows/Steps/JudgeGreenStep.cs`, `tests/Hoshin.Tests/Statecharts/JudgeGreenStepTests.cs`

**Interfaces:**
- Consumes: as Task 12, plus the plan's task list for `taskIndex` and `maxAttempts`.
- Produces: activity `judge-green`. Rejects any change to a test file fixed at Red or owned by an earlier task; runs the task's test command; on pass commits the work as `<type>(<task>): ...` (the plan's commit type, as today's two-commit split) and raises `task.passed` with `{ taskIndex = next, attempt = 0 }`; the chart's guard compares `taskIndex` with the plan's task count, written by `task-start` as `taskCount`. On fail raises `task.failed` with `{ attempt = attempt + 1, lastError }`. Already committed: `task.passed` without running.

- [ ] **Step 1: Write the failing tests:** `Drift_raises_changedAfterAccept_and_commits_nothing`, `Passing_work_is_committed_and_advances_the_task`, `Test_file_edit_fails_the_task`, `Earlier_tasks_test_edit_fails_the_task`, `Failing_tests_count_an_attempt`, `Last_task_passing_routes_to_review` (chart walk with stub Kata), `Exhausted_attempts_route_to_buildStuck`, `Green_is_committed_once`.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~Statecharts.JudgeGreenStepTests"`. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run.** Expected: PASS.
- [ ] **Step 5: Commit** `feat(statecharts): judge Green and commit the task's work`.

### Task 14: Review and publish

**Files:**
- Create: `src/Hoshin.Workflows/Steps/JudgeReviewStep.cs`, `PublishStep.cs`, `tests/Hoshin.Tests/Statecharts/JudgeReviewStepTests.cs`, `PublishStepTests.cs`

**Interfaces:**
- Consumes: `ReviewReader`, `ChangeGit`, `IGitCommitter.Push`, `IPullRequestClient` (existing), `AllowListedCommandRunner`.
- Produces:
  - `judge-review`: reads `review.md` the review run wrote in `changeDir`, validates it, commits it on `masterBranch`, raises `review.clean`, `review.findings` (any finding) or `review.high` (any `high` finding) with `problems` holding the finding titles.
  - `publish`: re-runs every task's test command on the branch tip; then pushes `branch` with credentials given only to this push (the process-isolation rule moves unchanged), opens a pull request through `IPullRequestClient`, raises `publish.succeeded` with `prUrl`, else `publish.failed` with `lastError`. Idempotent: an existing remote branch at the same tip and an open PR for it give `publish.succeeded` without pushing.

- [ ] **Step 1: Write the failing tests:** `Drift_at_review_or_publish_raises_changedAfterAccept`, `Review_commits_only_on_masterBranch`, `Clean_review_routes_to_publish`, `Any_finding_is_findings`, `High_finding_is_high`, `Invalid_review_is_step_error`, `Publish_pushes_once_and_records_the_pr` (bare remote in a temp folder, fake `IPullRequestClient`), `Failing_tests_at_publish_fail_it`, `Push_credentials_reach_only_the_push` (child environment of the test command run has no token variables).
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~Statecharts.JudgeReviewStepTests|FullyQualifiedName~Statecharts.PublishStepTests"`. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run.** Expected: PASS.
- [ ] **Step 5: Commit** `feat(statecharts): record the review and publish the change`.

### Task 15: The whole light track, without Kata

A scripted stand-in for the Workbench drives one change through the real host, so the chart, the steps and the contract are proven together before the Workbench exists.

**Files:**
- Create: `tests/Hoshin.Tests/Statecharts/ScriptedWorkbench.cs`, `tests/Hoshin.Tests/Statecharts/LightTrackWalkTests.cs`
- Modify: `src/Hoshin.Workflows/HoshinWorkflowsExtensions.cs` (all activities registered), `src/Hoshin.Host/Program.cs` if anything is missing

**Interfaces:**
- Consumes: everything above.
- Produces: `ScriptedWorkbench` in tests: polls the pending-run query of the design ("Kata runs in the Workbench"), drops any summary whose `state` is not the Kata step state for `run.step` (a timed-out request rests in `buildStuck` or `stopped` with its `run` still unmatched), puts the checkout on `run.branch` after checking `run.head`, applies a scripted edit per `run.step` (writes the fix documents, the tests, the implementation, the review), writes the outcome to a file, posts `kata.done` with `commandId = run.key`, and polls `GET /v1/commands/{id}` until it is not `pending`.

- [ ] **Step 1: Write the failing tests:**

```csharp
[Fact] public async Task Two_task_fix_reaches_done_with_the_expected_commits()
// branch log, oldest first: docs draft (master), then per task: test, work (no stubs when no signatures); review doc committed; PR recorded; repo entity "free".
[Fact] public async Task Hand_edit_after_accept_returns_to_draftDecision()
[Fact] public async Task Duplicate_and_stale_kata_done_move_the_change_once()
[Fact] public async Task Kept_outcome_for_a_timed_out_run_is_not_reposted_after_retry()
// writeTests times out into buildStuck with run.key = k1 and no kata.done; ScriptedWorkbench "restarts" holding k1's outcome on disk; it reads the entity, finds it not settled in writeTests with run.key == k1, marks k1 delivered without posting; then task.restarted; the new request (k2) is run and judged. Also pins the race the rule prevents: posting k1 while the re-entered request is still being written applies (guard sees the old run.key), so the rule is needed.
[Fact] public async Task Host_restart_while_waiting_on_a_run_keeps_the_request()
// Restart() while in writeTests: the pending query still returns the same run.key; the walk completes.
[Fact] public async Task Host_killed_mid_judge_commits_once()
// HostFixture.StartProcess; Kill() during judge-green's test run (a fixture test that sleeps 3 s, killed at 1 s, so the judge cannot have committed); start again on the same store; exactly one work commit, made after the restart.
[Fact] public async Task Timed_out_request_is_not_started()
// a request whose state timed out to buildStuck still has run.key != kata.key; ScriptedWorkbench does not start it.
[Fact] public async Task Second_change_waits_for_the_first()
```

- [ ] **Step 2: Run** `--filter "FullyQualifiedName~Statecharts.LightTrackWalkTests"`. Expected: FAIL until registration is complete, then PASS.
- [ ] **Step 3: Fix** whatever the walk exposes, in the task that owns it, with a test there.
- [ ] **Step 4: Run** the full suite: `dotnet test tests/Hoshin.Tests/Hoshin.Tests.csproj --filter "FullyQualifiedName!~BlackBoxConformanceTests"`. Expected: PASS on Windows; CI proves Linux.
- [ ] **Step 5: Commit** `test(statecharts): walk the light track end to end against the real host`.

## Part B: The Workbench (built from a session in the kata repository)

These tasks change `D:\workspaces\kata` and follow its own `CLAUDE.md`, `CONTRIBUTING.md` and `CONTRACTS.md`; the kata session owns the Rust and Angular detail. Each task names the behavior, where it lives, and the tests that prove it. They start once Part A's Task 15 is merged, and use the golden files from Task 8 as the contract.

### Task 16: Start the sidecar

- Where: `app/src-tauri/src/` (a new `hoshin_host.rs`, wired in `lib.rs`).
- Behavior: on launch, start `Hoshin.Host` with a fresh random token in `HOSHIN_HOST_TOKEN`, a free loopback port and the workspace's store folder; stop it with the app (the close guard already exists); show an error banner if it exits.
- Tests: `starts_the_host_with_a_fresh_token_each_launch`, `host_exit_is_reported`, `token_is_not_written_to_disk`.

### Task 17: Find, claim and start pending runs

- Where: `crates/kata-sdlc/src/` (a new `statechart.rs` client and `pending.rs`), `app/src-tauri/src/runs.rs`.
- Behavior: poll `GET /v1/entities?type=hoshin-light&status=waitingOnHuman&filter=run.key != kata.key&fields=run` every 2 s, and keep only summaries whose `state` is the Kata step state for `run.step` (a timed-out request rests in `buildStuck` or `stopped` with its `run` unmatched); for each request whose folder is free (existing claim rule), check out `run.branch` only if `run.head` is its tip and no other change holds the repository on another branch, discard leftovers of a dead run, and start the run under `run.key`. On start, do the same for every pending request it has neither running nor finished on disk.
- Tests: `pending_query_matches_the_contract_fixture`, `timed_out_request_is_not_started`, `head_mismatch_leaves_the_request_pending`, `orphaned_request_is_restarted_under_the_same_key`, `two_requests_for_one_folder_start_one_run`.

### Task 18: Build the run-spec from the request

- Where: `crates/kata-sdlc/src/permissions.rs`, `runspec.rs`.
- Behavior: the run-spec comes from `permissions.rs` (the only copy of the rules) plus the request's `denyPaths`; add the rules the design lists under "Enforcement per step" (`--no-verify`, `core.hooksPath`, inline aliases, `.git/hooks`, `.claude/settings*`, `.git/hoshin`, `.hoshin.json`, `change.jsonc`); an empty credential helper and `GIT_SSH_COMMAND=false`; `auth.bare = true`; `ask_user` disabled unless `interactive`; the skill from `run.skill` and the brief from `run.brief`. Draft and review runs work in the master repository (`run.repo`): the draft may write only the change folder's three documents, the review only `review.md` there, and both may read the product repository.
- Tests: `review_may_write_only_its_review_file`, `deny_paths_become_edit_and_write_denials`, `push_fails_however_it_is_spelled` (`git -C . push`), `non_interactive_runs_cannot_ask`, `runs_are_bare`.

### Task 19: Deliver `kata.done` and the engineer's decisions

- Where: `app/src-tauri/src/runs.rs`, `history.rs`, and the change page in `app/src/`.
- Behavior: write the outcome (the `KataOutcome` contract) to disk before posting; post with `commandId = run.key`; poll until not `pending`; mark delivered on `applied`, `dropped_stale` or `dropped_unhandled`. On start, before accepting any command from the engineer, go through each undelivered outcome. Re-post it with the same bytes only if its key equals the entity's current `run.key` and the entity is `waitingOnHuman` in that Kata step's state. Otherwise mark it delivered without posting (design, "Completion is not lost": before a re-entered request settles, the previous run's key still passes the guard). The change page reads the entity and its transitions, shows the draft, and sends `draft.accepted` with the three blob ids it displayed, or `draft.revise` with a note; `buildStuck` offers `task.restarted`, `stopped` offers `build` with instructions and `abandon`. For `hoshin-light` changes, `coordinator`, `offer` and `round` are switched off.
- Tests: `outcome_is_on_disk_before_post`, `pending_is_polled_not_resent`, `redelivery_after_crash_sends_the_same_bytes`, `kept_outcome_is_not_reposted_when_run_key_moved_on`, `startup_reposts_finish_before_engineer_commands`, `accept_sends_the_blob_ids_shown`, `sequencing_is_off_for_statechart_changes`.

## Part C: Acceptance

### Task 20: Run a real small fix through the Workbench

Done by the engineer, with a session recording the evidence in `docs/review/LIGHT-TRACK-RUN-1.md`. The pass conditions are the design's "First step" list, on v0.3.0 and the real Workbench:

- [ ] The fix reaches `done` with the commits Hoshin makes today.
- [ ] The draft run streams in the Workbench, asks one question there, and the engineer answers it there.
- [ ] Editing the plan by hand after acceptance sends the change back to `draftDecision` before any build run starts.
- [ ] Closing the Workbench during a Kata step and opening it again leads to a fresh run that continues from git, with no duplicate commits.
- [ ] Killing the Workbench after a run ends, before `kata.done` is acknowledged, leads to the outcome being published on the next start and the change moving on once.

Deadline recovery is not repeated here: with a seven-day deadline it would take a week, and Task 4 proves it on the same host.

If any fails, revise the design before the `hoshin-full` plan is written.
