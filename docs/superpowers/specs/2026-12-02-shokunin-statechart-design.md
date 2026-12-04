# Hoshin as a Shokunin statechart (design)

Status: direction agreed by the engineer on 2026-12-02. Not approved for building. The light-track prototype in "First step" ran on 2026-12-03 and passed all seven conditions (`prototypes/hoshin-on-shokunin/README.md`); this revision corrects the design where the prototype showed Shokunin behaves differently from what it assumed. This document describes a proposed architecture, not current behavior; `DESIGN.md` still owns how Hoshin works today.

This design builds on the earlier proposal "Hoshin as steps and tracks on Shokunin" (`docs/proposals/2026-11-29-hoshin-on-shokunin.md`, branch `ccr-f208a5f7-pzq4lc`, not merged). It keeps that proposal's core (orchestration moves to Shokunin statecharts, Hoshin keeps its capability as steps) and supersedes it where the engineer has since decided differently or where Shokunin has changed. "Relation to the 2026-11-29 proposal" lists each difference.

## Intent and why

Hoshin has grown too big: too many guards, too much ceremony and too many moving parts. Most of that weight is orchestration that Hoshin wrote by hand: a state machine that works out the next step (`WorkflowEngine.Next`), a runner and driver that advance it, an event runner, a hook layer that hands each step to the agent and decides when a turn may end, and a PreToolUse guard that tries to stop the agent from doing things outside its step.

Shokunin already provides that orchestration as tested, durable infrastructure: statecharts whose state is a stored row (ADR-0015), XState-shaped definitions with SCXML semantics (ADR-0016), JMESPath guards (ADR-0017), human-gated states and deadlines (ADR-0019), and a crash-safe transition workflow with an epoch gate (ADR-0022). Kata already runs one headless coding-agent session from a run-spec, with a fixed permission list for that session.

The proposal: Hoshin keeps the capability no other tool provides (documents, Red/Green, verdicts, checks, baselines, publishing, change copies) as a library of deterministic steps, and gives up the orchestration. A change becomes a Shokunin statechart entity whose states run Kata steps, judge steps and human decisions.

## Decisions (the engineer's)

- **Hoshin runs as a Shokunin statechart with Kata steps and decision steps.** No Claude Code or Antigravity hook path, no Microsoft Agent Framework host.
- **Tests are written from the spec by a separate step, against signatures the plan defines.** The plan writes each task's public signatures. A scaffold step writes them as stubs, a test step writes the tests, and the implement step may not change those tests.
- **Permissions are static deny lists, one per Kata step.** Each Kata step is one agent session with its own run-spec, so a fixed list per step replaces the step-aware guard.
- **Git wins.** When the entity's stored state and git disagree (a document edited by hand after acceptance, a commit made outside the flow), the facts in git win. Judge steps detect the drift and send the change back to the matching decision state.
- **Kata steps stay interactive where needed.** A step may ask a person a question and wait for the answer. The statechart decides which steps may ask.
- **The Workbench hosts every Kata run and presents the change; the statechart owns everything else.** A Kata step is a state that requests a run and waits for `kata.done`. The Workbench starts the run in its own run table, streams it, carries its questions and permission prompts, and publishes `kata.done` when it ends. The change's sequencing, acceptance, build rounds and publishing move out of the Workbench into the statechart. Workspace creation and context maintenance stay in the Workbench ("The Workbench").
- **The work skills stay reusable.** Intent, spec, plan, context, review, fix, implement (and the new scaffold, write-tests and plan-review procedures) describe how to do the work and carry no workflow mechanics. The workflow-control skills (build, accept, decline, done, reopen, override, retry, abandon, setup) are dropped; the statechart is the workflow.
- **One change per product repository at a time.** A repository entity in the host holds the rule ("One change per product repository").
- **No git worktrees.** Changes build in the product repository's checkout, one at a time, and Red is observed in place.
- **Shokunin lifts its runtime limits before Hoshin builds on them (2026-12-03).** The prototype ran into four limits of Shokunin v0.2.0's runtime and had to work around each of them. The engineer decided not to make those workarounds permanent: Shokunin changes first, and the Hoshin build-out starts once it has. The four requests are filed as satish-krishna/shokunin#72, all required. This design assumes they land, and relies on the runtime contract in "What Hoshin needs from Shokunin's runtime". The workarounds the prototype needed are listed there too, as the fallback if a request is declined.
- **Skill output is checkable outside the statechart.** The skills plugin ships a `hoshin check <document>` command on the judge steps' validator ("Skills").

## Approaches considered

- **A. Replace the guard with deny rules in the settings file.** Rejected. A deny rule in a shared `settings.json` applies to every session in the repository, has no step awareness, and returns a generic message. It also does not stop shell writes such as `python -c` on a protected path.
- **B. Keep the hook harnesses and slim the guard.** Deleting the step-aware rules (they duplicate verdict checks) and keeping a static list removes about 700 lines of source and 1,050 lines of tests. Correct, but it removes about 3% of Hoshin and leaves the orchestration in place.
- **C. Run on the Microsoft Agent Framework host.** Its scoped tools give step-precise enforcement without a guard. Rejected: the engineer runs Hoshin through Kata, not MAF.
- **D. Hoshin as a Shokunin statechart (picked).** Orchestration becomes data, the guard disappears, and each step gets exact permissions. Costs a port and adds two risks described below: a second store of state next to git, and a run's completion that must cross from the Workbench to the host without being lost.

Within D, two ways to run a Kata step were considered. **The host launches Kata** (`Kata.Workflows`' `kata-launch`): rejected, because the launcher reads Kata's output only when the run exits (`ReadToEndAsync` in `InProcessKataLauncher`), so nothing streams to the Workbench, and the Workbench sees only runs it started itself. Making it stream and carry questions would rebuild in .NET what the Workbench already has. **The Workbench runs Kata and the state waits on an event** (picked): streaming, questions, permission prompts, replay and the one-run-per-folder claim rule come from the Workbench as it is.

## Relation to the 2026-11-29 proposal

| Topic | 2026-11-29 proposal | This design | Why |
| :--- | :--- | :--- | :--- |
| Orchestration in Shokunin, capability as steps | Yes | Same | Agreed |
| One statechart definition per track (`hoshin-full`, `hoshin-light`) | Yes | Adopted | A new track is a new definition, not a guard on shared states |
| Explicit `stopped`, `rejected` and `abandoned` states with `reopen`, `abandon` and `build` exits (REAL-RUN-1 F4) | Yes | Adopted | A missing exit is visible in the definition |
| Attempt counter reset when a task's state is entered from outside the retry loop (REAL-RUN-1 F7) | Yes | Adopted | Correcting the plan mid-build must not burn attempts |
| Who runs the agent | A harness (Claude Code plugin with thin hooks, Kata, MAF) fetches the work and posts `work.submitted`; the state parks until then | A Kata step: the state requests a run, the Workbench runs it through Kata and publishes `kata.done`; the state parks until then | Close to the proposal's parked state, with one harness. The engineer decided Hoshin runs only through Kata, and the Workbench is Kata's run host |
| The guard | Stays, smaller, reading the entity's state and the work's scope | Gone; a static deny list per Kata run-spec, with judge steps as the enforcement | The engineer decided on static deny lists; each Kata step is its own session, so a fixed list per step is exact |
| Where Hoshin's steps live | A module inside the Shokunin repository (`Shokunin.Modules.Hoshin`) | A package outside Shokunin (`Hoshin.Workflows`), consumed by a Shokunin host the way `Kata.Workflows` is | Shokunin #68 (2026-12-02) moved the Kata and Triage steps out "so Shokunin remains domain-agnostic" |
| Accepted-document pins (`source_*_commit`) | Kept as a record; "they no longer gate anything; the state does" | They gate: every judge step reconciles the entity with git, and drift sends the change back to the document's decision state | The engineer decided git wins |
| Who writes tests | The implementer, test first | A test step writes them from the spec against signatures the plan defines; the implementer may not change them | The engineer's decision, to stop tests being written to fit the code |
| Hosting | Local Docker with Postgres and Keycloak | A small host process on the FileSystem store (Shokunin #67, after the proposal), started by the Workbench as a sidecar | Running Hoshin should not require Docker |
| Shokunin's quarantined correctness proofs (#26, #45, #50, #52) | Must be fixed before the durable runtime is used | All four issues are closed (`docs/system-constraints.md` §4); `StaleEnterStateReadTests` still carries the `Flaky` trait pending sustained green runs | Shokunin fixed them after the proposal |
| Multi-repository changes | One entity per repository with a parent, or one entity walking the schedule; decided in a spike | A parallel or sequential loop inside the `build` workflow; single-repository first | Flat charts defer parent and child entities (ADR-0015) |

## Design

### The entity

A change is one statechart entity. Each track is its own definition and entity type, `hoshin-full` or `hoshin-light`, versioned in Shokunin's definition catalog (ADR-0031); an entity keeps the version it was created against. Its data holds pointers and facts that guards need, never copies of documents:

| Field | Meaning |
| :--- | :--- |
| `system`, `repos` | Which system and which repositories |
| `attempt`, `maxAttempts` | The current task's attempt count and its cap |
| `branch`, `base` | The change's branch and its base |
| `accepted.intent`, `accepted.spec`, `accepted.plan` | The blob id of each document as the engineer accepted it, written from the accept command's payload |
| `tasks` | Task ids, order and status summary, for the build loop and the Workbench |
| `taskIndex` | The task the build loop is on |
| `run` | The Kata run the current state has requested: correlation key, step, repository, brief, the branch and `HEAD` the run must start on, and the step's deny paths, until its `kata.done` arrives |
| `kata` | The outcome the last `kata.done` carried; its `key` must equal `run.key` for the transition to fire |

### States

```mermaid
stateDiagram-v2
    [*] --> intent
    intent --> intentDecision: intent.drafted
    intentDecision --> spec: intent.accepted
    intentDecision --> intent: intent.revise
    spec --> specDecision: spec.drafted
    specDecision --> plan: spec.accepted
    specDecision --> spec: spec.revise
    plan --> planDecision: plan.drafted
    planDecision --> awaitingRepos: plan.accepted
    awaitingRepos --> build: repos.granted
    planDecision --> plan: plan.revise
    build --> review: build.succeeded
    build --> buildStuck: build.exhausted / task.blocked
    build --> planDecision: plan.changedAfterAccept
    buildStuck --> build: task.overridden / task.restarted
    review --> fix: review.findings
    review --> checks: review.clean
    fix --> review: fix.succeeded
    checks --> baselineDecision: checks.failedOnBase
    checks --> publish: checks.passed
    baselineDecision --> checks: baseline.approved
    publish --> done: publish.succeeded
    publish --> stopped: publish.failed
    review --> stopped: review.high
    stopped --> awaitingRepos: build
    stopped --> plan: reopen
    stopped --> abandoned: abandon
    intentDecision --> rejected: intent.rejected
    done --> [*]
    abandoned --> [*]
    rejected --> [*]
```

This is the full track (`hoshin-full`). The light track (`hoshin-light`) is a second definition that starts at one drafting state for the combined intent, spec and plan, one decision state that accepts all three, then the same build half. Every drift event (`*.changedAfterAccept`) routes to the decision state of the document that changed; only one is drawn above. `review.high` stops the change, and the engineer's `build` event with instructions sends it back to `build`, as `/hoshin:build <instructions>` does today.

The attempt counter advances when a failed task is retried inside the build loop, and resets when `build` is entered from `awaitingRepos` or `buildStuck`. That reset is the fix for REAL-RUN-1 F7.

Releasing the repository hold is the entry activity of the states a holding change leaves the build half for: `done`, `stopped`, and the decision state a drift event returns to. The release is idempotent (it releases only a hold this change has), so a decision state runs it on every entry, whether or not the change holds anything. `done` is terminal and its activity runs before the entity closes ("What Hoshin needs from Shokunin's runtime", item 3). `stopped` releases because a stopped change can sit for days. `abandoned` and `rejected` are reached only from states that hold nothing.

**Accepting a document records what the engineer saw.** The accept command (`plan.accepted` and its siblings) carries the blob id of the document as the Workbench showed it, and the transition merges it into `accepted.<doc>`; Shokunin merges a command's payload into entity data on the transition (`ApplyTransitionStep`). The transition's guard requires that field, so an accept without it is dropped. No activity runs on acceptance, and accepting again after a hand edit records the edited document's blob.

### What Hoshin needs from Shokunin's runtime

The chart above assumes satish-krishna/shokunin#72 is done. Each item is a behavior the design relies on, numbered as its request in #72, with what the prototype had to do on v0.2.0 without it (the fallback if the request is declined).

| # | Behavior the design relies on | Used by | Workaround on v0.2.0 |
| :--- | :--- | :--- | :--- |
| 1 | A pending deadline is re-armed for its remaining time when the host starts | Every `kata.done` wait and every decision state with a deadline | None in the host: the Workbench scans on start for entities waiting on a run it neither runs nor has finished, and restarts those runs |
| 2 | An activity that ends with a payload and no event writes the payload and settles the entity in its state; recovery does not relaunch a settled activity | Each Kata step is one state (record the run request, then wait); release and claim on entry to `stopped`, `awaitingRepos` and decision states | A request state raising `run.requested` into a separate `*Running` state for each Kata step; `stopping` and `driftRelease` working states in front of `stopped` and the decision states |
| 3 | A terminal state may run an activity; the entity closes when it settles | Release and copy removal on entry to `done` | A `finishing` state in front of `done` |
| 4 | A command that arrives while an activity is in flight is held until the entity settles, then applied or dropped | `kata.done` arriving while a Kata step's entry activity is still writing its request; claims and releases arriving at a repository entity mid-activity | Senders retry a dropped command under a new id, and receivers are idempotent on the sender, not the command |

One question rides on #72 without being one of its four requests: whether a self-transition re-enters its state and re-runs the entry activity. "One change per product repository" is drawn so that it does not depend on the answer.

### Three kinds of step

- **Kata step.** One state. Its entry activity reconciles with git ("Git wins") and either raises `<doc>.changedAfterAccept` or ends with no event and a payload holding the run request in `run` (correlation key, step, brief, the change's branch and the commit to start on, the step's deny paths); the entity settles in the state and waits for `kata.done` ("What Hoshin needs from Shokunin's runtime", item 2). A `kata.done` that arrives before the request has settled is held until it has (item 4). `kata.done` carries the outcome under `kata`, and its transition is guarded by `data.kata.key == data.run.key`, so the outcome of an older run is dropped as unhandled. The Workbench starts one agent session with one work skill, the request's brief and a run-spec holding that step's deny list. The outcome is the Kata run's exit and diff; the judge step that follows decides what it means.
- **Judge step.** A deterministic C# step from Hoshin's library, a `SchemaStep<TInput, TOutput>` constructed through DI (ADR-0026). It validates and commits a document, observes Red or Green, runs checks, or publishes, then emits a named outcome event for the chart to route on (ADR-0016's semantic outcome events). Judge steps read git, never trust the entity alone. Activity launch is at least once (ADR-0014), so a judge that commits is idempotent on its work id and the attempt's start `HEAD`. A judge that runs builds and tests runs as an activity, never inside the dispatcher's transition (ADR-0023).
- **Decision state.** A state that waits for an event published through the intake edge, with at most an entry activity that ends without an event (releasing a hold): `plan.accepted`, `baseline.approved`, `task.overridden`. It may carry a deadline (ADR-0019). The Workbench, a CLI or another client submits the event through `POST /v1/entities/{id}/commands`, the same intake `kata.done` uses; there is no second code path for human decisions.

### The build loop

A flat statechart cannot hold one state per task (ADR-0015 defers hierarchy), but it can hold a cycle. `build` in the diagram above stands for seven states that run once per task, with the current task in the entity's `taskIndex` and the attempt in `attempt`. Every Kata step is therefore a state of the entity, never a step inside a running workflow, so every `kata.done` goes through the entity's command endpoint and every position in the loop survives a host restart in the entity row.

An earlier draft ran the loop as a Shokunin `While` workflow inside the `build` state's activity. That was dropped: Shokunin exposes no HTTP route for publishing an event to a waiting workflow step (only the in-process `IWorkflowHost.PublishEvent`), and on the FileSystem store WorkflowCore keeps its instances in memory, so a host restart would lose the loop's position.

```mermaid
stateDiagram-v2
    [*] --> taskStart: build entered (attempt reset)
    taskStart --> scaffold: task.ready [task has signatures]
    taskStart --> writeTests: task.ready [no signatures]
    taskStart --> implement: task.ready [tests committed]
    scaffold --> judgeScaffold: kata.done
    judgeScaffold --> writeTests: scaffold.passed
    judgeScaffold --> buildStuck: scaffold.failed
    writeTests --> judgeRed: kata.done
    judgeRed --> implement: red.observed
    judgeRed --> buildStuck: red.failed
    implement --> judgeGreen: kata.done
    judgeGreen --> taskStart: task.passed [more tasks] / taskIndex + 1, attempt reset
    judgeGreen --> review: task.passed [last task]
    judgeGreen --> implement: task.failed [attempts left] / attempt + 1
    judgeGreen --> buildStuck: task.failed [attempts exhausted]
```

`scaffold`, `writeTests` and `implement` are Kata steps; the three judges are judge steps. Any Kata or judge state can also raise `plan.changedAfterAccept` (to `planDecision`) or `step.error` (an activity that threw, to `buildStuck`), and each Kata step state can raise `<state>.timedOut` from its deadline; these are not drawn.

`taskStart` is an activity that reads the current task from the accepted plan and from git and raises `task.ready` with `hasSignatures` and `testsCommitted`. It decides where the task starts, for three reasons:

- **Scaffold is skipped when the task adds or changes no signature.** In the prototype every task was a change to an existing method body, so all eight scaffold runs wrote nothing and committed an empty stubs commit, at about $0.09 and 16 s each. The plan states each task's signatures ("Skills"); an empty list sends the task straight to `writeTests`.
- **A task resumes where it stopped.** `buildStuck` re-enters the loop through `taskStart`, never at `scaffold`. If the task's tests are already committed (the `test:` commit for this task is on the branch), the task resumes at `implement`. Re-entering at `scaffold` would add a second stubs commit, and the write-tests run would find nothing to change, so `judgeRed` would raise `red.failed` and the change would be stuck again.
- **Each step is idempotent per task, not only per run.** A judge that finds its task's commit already on the branch emits its success event without running again.

The `[more tasks]`, `[attempts left]` and `taskStart` conditions are first-match JMESPath guards over the entity's data and the event payload (ADR-0017). The judge activity writes `taskIndex` and `attempt` in the payload of the event it raises; Shokunin merges the payload into entity data, validated against the definition's `dataSchema` (ADR-0020), and the guards then read the written values. Transitions compute nothing; a counter is always written by an activity.

What each judge checks:

- **Scaffold:** the diff touches only the production files the plan names for the task, the code compiles, and every new member body only throws. If proving "only throws" needs a parser per language, stop and reconsider before building it for more than one language.
- **Red:** the test step's diff touches only test paths, the tests compile against the stubs, and each test fails at runtime. A compile failure is not Red. Red is observed in the change's own checkout against the committed stubs, so today's separate Red-check worktree (`RedWorktree`, `.git/hoshin/worktrees/red-check`) is not needed and is deleted. This design uses no git worktrees anywhere.
- **Green:** the implement step's diff does not touch any test file fixed at Red, and does not touch a test file owned by an earlier accepted task. The task's test command passes in the change's checkout. Then the existing two-commit split (`test`, then the work type) applies.

### Enforcement per step

Each Kata step's run-spec carries a fixed deny list for that step. Kata already builds per-run lists in `crates/kata-sdlc/src/permissions.rs` (push, `gh`, `git remote`, other repositories, other documents of the change, the parse cache, other copies) and removes GitHub tokens from build and review runs. These rules move there or to a single owner Kata and Shokunin both read:

- Rules the current guard has and Kata's list lacks: `--no-verify`, `core.hooksPath`, git aliases defined inline, `baseline approve` and `baseline retake`, `.git/hooks`, `.claude/settings*`, `.git/hoshin`, `.hoshin.json`, `intent/**/hooks`, `change.jsonc`.
- Credentials, not just tokens: on Windows, Git Credential Manager or an SSH key authenticates `git push` even with the GitHub token variables removed, and `Bash(git push:*)` is a prefix match that `git -C . push` gets past. Each run gets an empty credential helper and `GIT_SSH_COMMAND=false`, so a push fails however it is spelled.
- The rules have one copy. The run request names the step, the change and the repository; the Workbench builds the run-spec from `permissions.rs` in process, so the host never sees the rules. Rewriting `permissions.rs` in C# would give two copies that drift (rule R1).

- Runs are bare. The run-spec must be the only source of rules besides the skill. In the prototype, runs on the engineer's own Claude login (`auth.bare = false`) switched off personal plugins and the personal `CLAUDE.md` through `given`, but the personal hooks could not be switched off (one blocked a command in five runs), and the personal effort setting and output style reached the agent. Kata steps run with `auth.bare = true` and a token, or under a dedicated profile with no personal settings.

Deny lists keep honest agents on track. They do not stop a shell command that writes to a protected path in a way no pattern anticipates. The judge steps are the enforcement: every protected fact is checked on the diff or the hashes after the step, as in the build loop above and in "Git wins" below. The prototype saw both layers work: with the implement step's `Edit`/`Write` deny rules on the task's test files, Claude refused a forced test edit and the agent did not try the shell; with the rules off, `judgeGreen` rejected the edit on both attempts.

### Git wins

The entity stores where the change is; git stores the facts. Every Kata step and every judge step that depends on an accepted document first checks that the document at the change's head is still the one accepted. It compares the document's blob id at `HEAD` with the blob id recorded at acceptance (`accepted.<doc>`), not a commit with `HEAD`, because the judges commit on top of the accepted documents. If they differ, it emits `<document>.changedAfterAccept`, and the chart returns to that document's decision state, whose entry activity releases the repository. Checking in the Kata step's entry activity, before a run is requested, matters: in the prototype the check ran only in the judges, so the drift was found after one wasted Kata run. Reading a document for the check uses the change's branch by ref (`git show <branch>:<path>`), never a checkout switch, because another change may be building in the checkout. Judge steps that write (commits, verdicts) are idempotent against git: running one again after a crash finds its work already done and emits the same outcome.

Hoshin's run state in `.git/hoshin` (ledger, verdicts) is hashed before each Kata step and compared after it. A change the Hoshin library did not make fails the step. This replaces `GuardTamperingProtection.DetectMissingRunMarkerTampering`.

### Kata runs in the Workbench

Every Kata run is a Workbench run. The host never starts Kata; `Kata.Workflows`' `kata-launch` is not used.

```mermaid
sequenceDiagram
    participant H as Shokunin host (sidecar)
    participant W as Workbench backend
    participant K as kata run
    H->>H: enter Kata step: reconcile, record run request (key, step, repo, brief, branch, HEAD), settle in the state
    W->>H: GET /v1/entities, then GET /v1/entities/{id} for each entity in a Kata step state
    W->>W: claim the folder, check branch and HEAD match the request, build the run-spec from permissions.rs
    W->>K: start the run
    K-->>W: KataEvent stream (streamed and replayed by the Workbench)
    K-->>W: ask.* and permission.* events
    W-->>K: answer and decide control lines
    K-->>W: run ends (exit, diff)
    W->>W: write the outcome to disk
    W->>H: POST /v1/entities/{id}/commands (commandId = correlation key, event kata.done, payload = outcome)
    H-->>W: 202, command resource
    W->>H: GET /v1/commands/{commandId} until applied or dropped
    H->>H: judge step reads git and emits the outcome event
    W->>W: mark the outcome delivered
```

- **Questions and permission prompts** use the Workbench's existing `ask.*` and `permission.*` handling. Nothing about them enters the entity.
- **Who may ask:** a flag on each Kata step in the chart, carried in the run request, not in the skill. Intent, spec and plan may ask. Scaffold, tests and implement may not; the Workbench builds their run-spec so that `ask_user` fails at once, and the judge step turns that into `task.blocked`, routed to `buildStuck`.
- **The outcome is a hint, not a verdict.** `kata.done` tells the host to look; the judge step that follows reads git. A wrong, late or repeated `kata.done` causes at most one more idempotent judge run.
- **Completion uses Shokunin's existing command intake.** `POST /v1/entities/{id}/commands` takes a required caller-chosen `commandId` as its idempotency key, an `event` and a JSON object `payload`, and answers 202 with a command resource whose status is `pending`, `applied`, `dropped_unhandled`, `dropped_stale` or `error`. The run's correlation key is the `commandId`. A replay whose fingerprint (canonical JSON of the command) matches returns the stored outcome; the same key with a different payload is rejected. So the Workbench must resend the exact outcome it first sent, which is why it keeps it on disk.
- **Completion is not lost.** The Workbench writes the outcome to disk before it posts, and on start posts again every outcome whose command is not yet `applied` or dropped. A `kata.done` that arrives after the entity has moved on comes back `dropped_stale` or `dropped_unhandled`, and the Workbench marks it delivered. Each Kata step state carries a deadline (ADR-0019), so a run nobody finished shows up as `<state>.timedOut` rather than waiting forever. The host stops whenever the Workbench closes, so the deadline must survive restarts; it does once Shokunin re-arms pending timers on start ("What Hoshin needs from Shokunin's runtime", item 1). On v0.2.0 it does not: timers are in-memory WorkflowCore instances on the FileSystem provider, and nothing recreates them.
- **A pending run survives the Workbench.** On start, the Workbench lists every entity in a Kata step state whose run it has neither running nor finished on disk, discards uncommitted changes in that checkout (agents never commit, so only a dead run's leftovers are lost), and starts the run again under the same correlation key.
- **The run starts where it was requested.** The request records the change's branch and the commit the run must start on. The host never switches the product checkout. The Workbench puts the checkout on the requested branch when it starts the run, and leaves the request pending while another change holds the repository on a different branch or the branch's tip differs from the recorded commit. In the prototype, request steps switched the checkout when the run was requested while the driver started runs later, one at a time; two drafts requested together left the first one running on the second change's branch. Its judge refused to commit, so nothing wrong landed, but that change was lost to `stuck`.
- **Finding pending runs costs one read per waiting entity.** `GET /v1/entities` returns summaries without `data`, so the Workbench reads each entity in a Kata step state to see its `run`. Fine for a desktop with a handful of changes; a `run` field or a filter on the list is a Shokunin request if it is not.
- **A killed run is started again, not resumed.** If the Workbench or the run dies, the request is still pending in the entity, and the Workbench starts a fresh run for it, which continues from what the documents and commits show. If the run ends but fails, its `kata.done` still goes to the judge, which reads git and decides. The claim rule (never two runs in one folder) stops a second run while an old one is still alive. No attempt is made to make a live session durable.
- **Nothing runs while the Workbench is closed.** The host can be stopped with it; the entity waits in its state. This is a decision, not a defect: the target is a desktop, and a run needs its host.

### The Workbench

The Workbench is the presentation host and the host for Kata runs. It decides nothing about where a change goes next.

| Stays in the Workbench | Moves to the statechart |
| :--- | :--- |
| Workspace creation and setup, and migration of an ai-sdlc workspace | Which step runs next, for every change (`kata-sdlc`'s `coordinator`, `offer`, `round`, and the sequencing in `build_host`) |
| Context maintenance: running and refreshing a repository's context file | Accepting and rejecting documents (`accept`): the Workbench submits `<doc>.accepted` or `<doc>.revise` as a command |
| The run host: the run table and claim rule (`runs`), streaming and replay (`history`), questions and permission prompts, the close guard | Declaring a change done and opening its pull requests (`done`, `pull_requests`): `PublishStep` |
| Pages: the home page, the change page, the Changes view, review findings, checks, all read from the entity (`GET /v1/entities/{id}` and its `/transitions`) and git | Build rounds and when the review starts |
| Starting the host sidecar | Removing a finished change's copy, as `done`'s entry activity |
| | Product repository holds (`holds`): a repository entity per product repository ("One change per product repository") |

### One change per product repository

The engineer's rule: at any time, at most one change builds in a product repository. The rule spans changes, so it cannot live in one change's entity; it lives in a second entity type in the same host, `hoshin-repo`, one entity per product repository.

```mermaid
stateDiagram-v2
    [*] --> free
    free --> granting: claim
    granting --> held: granted / holder = change
    held --> queueing: claim from another change
    queueing --> held: queued / queue + change
    held --> releasing: release
    releasing --> free: released [queue empty]
    releasing --> granting: released [queue not empty] / holder = next
```

`granting`, `queueing` and `releasing` are working states: transitions compute nothing, so only an activity can set `holder` or append to `queue` ("The build loop"), and each raises its event as soon as it has written. The prototype ran this shape (`poc-repo`). A claim or release that arrives while one of them runs is held until the entity settles in `free` or `held`, then applied ("What Hoshin needs from Shokunin's runtime", item 4). If Shokunin's answer to the self-transition question allows it, `held` could instead update itself on `claim` through a self-transition and drop `queueing`; the design does not depend on that.

- **Identity.** The repository entity's id is derived from the repository's normalized path, lowercase (NTFS folds case, risk 4). Its data holds `holder` (a change entity id) and `queue` (waiting change ids, first come first served).
- **Claiming.** Entering `awaitingRepos` runs `ClaimRepositoriesStep`, which submits `claim` to each repository entity the plan names. A repository entity answers a claim, held or queued, by submitting `repo.granted` to the change once the change is its holder; the change leaves `awaitingRepos` when it holds every repository it named.
- **How long a hold lasts.** From `build` through `review`, `fix`, `checks`, `baselineDecision` and `publish`. `buildStuck` keeps the hold, because the change is waiting for the engineer to decide. `ReleaseRepositoriesStep` is the entry activity of `done`, `stopped` and every decision state, and ends without an event: it releases only a hold this change has, so a decision state entered without one does nothing. `done`'s runs before the entity closes ("What Hoshin needs from Shokunin's runtime", item 3). `stopped` releases because a stopped change can sit for days; sending it back to `build` claims again through `awaitingRepos`.
- **What the hold does not cover.** The hold serializes the build half. Anything else that runs a Kata step in the product checkout (a draft that reads the code, a review) runs while another change may hold the checkout on its own branch. Drafting documents never writes to the product checkout: they live in the master repository. A run that only reads the product repository reads whatever branch the holder left checked out, so the request records which branch it expects, and the Workbench's branch and `HEAD` check ("Kata runs in the Workbench") applies to every Kata step, not only the build half.
- **Leaked holds.** Every exit from the build half must release, and one missed exit locks the repository for good (the REAL-RUN-1 F4 kind of bug). As a backstop, the repository entity checks its holder whenever it receives a claim: if the holder is no longer in a holding state, it drops the hold and grants the next change.
- **Deadlock.** A change that needs several repositories claims them in sorted id order, so two changes can never each hold what the other waits for. Kata's current rule takes all or none at once; sorted claims give the same safety without one transaction over several entities.
- **Commands between entities.** Claims, releases and grants go through the command intake with deterministic lowercase `commandId`s (for example `claim-<repo>-<change>-<entry seq>`), so a relaunched step sends the same command and the store's idempotency absorbs it. A command that arrives while the receiver's activity runs is held, not dropped (item 4), so one id per command is enough. The repository's activities are still idempotent on the change id (a change already holding is granted again, a change already queued is not queued twice), because a change that re-enters `awaitingRepos` claims again under a new entry seq. On v0.2.0 such a command was dropped and the prototype had to retry under a new id (finding 5). A step inside the host submits them in process through `CommandSubmitter`, which is public and registered by the Entities module, so it gets the same idempotency as the HTTP endpoint.
- **The Workbench.** It shows each repository's holder and queue from `GET /v1/entities`, and decides nothing.

The cut on the Kata side is as large as the one on Hoshin's. Until the moved parts are deleted from `kata-sdlc`, the Workbench and the statechart both decide what runs next, and they will disagree. The prototype runs the light track with those parts switched off for its change; the deletion follows only once the prototype passes.

### Where the code lives

| Repository | What it gets |
| :--- | :--- |
| Hoshin.Net | `Hoshin.Workflows` (judge steps, briefs, the track definitions) and `Hoshin.Host`, a small ASP.NET Core app on Shokunin's packages (v0.2.0): `Shokunin.Hosting`, `Shokunin.Hosting.AspNetCore` (dedicated mode, `UseShokuninHost`), `Shokunin.Hosting.Persistence.FileSystem` and `Shokunin.Auth.LocalToken`, with `AddHoshinWorkflows()`, bound to loopback. The existing `Hoshin.Workflow` library is left as it is until the build-out replaces it. |
| kata | The Workbench: start the sidecar with a fresh `Security:LocalToken` on each launch, read pending run requests and restart orphaned ones on start, build the run-spec, submit `kata.done` with the outcome kept on disk until applied or dropped, and send each accept command with the blob id of the document it showed. Later, the deletion of the moved parts of `kata-sdlc`. |
| shokunin | Packaging is done. satish-krishna/shokunin#71 (release v0.2.0, ADR-0036) ships the host composition as packages: a headless `Shokunin.Hosting` with `AddStep<TStep>(logicalName)` and `ShokuninRuntimeHostedService`, `Shokunin.Hosting.AspNetCore`, one persistence bundle per provider, and `Shokunin.Auth.LocalToken`; `Shokunin.Host` is now a thin reference executable over them. Workflow definitions published to the catalog are registered in WorkflowCore on publish and again on every start, before `ActivityStartupRecovery`, so Hoshin's activity workflows ship as catalog definitions and survive restarts without the hand registration the prototype did. The packages publish to a private GitHub Packages feed, so every machine that builds `Hoshin.Host` needs a token for that feed. The prototype still builds against v0.2.0 through the kept `HostComposition` wrapper; it was not run again. What Hoshin still needs from Shokunin is runtime behavior, not packaging, and v0.2.0 changed none of it (`Shokunin.Statecharts` source is untouched): the four items of "What Hoshin needs from Shokunin's runtime", filed as satish-krishna/shokunin#72, which this design assumes. `data` on the entity list would save the Workbench one read per waiting change; it is not required. satish-krishna/shokunin#69, resolved by satish-krishna/shokunin#70, made FileSystem a full `Shokunin.Host` provider: a file-backed `ICommandStore` that runs the command store contract tests, loopback-only local bearer authorization that refuses a non-loopback binding, and `ActivityStartupRecovery`, which relaunches the activity of every entity left `InProgress` when the host stops mid-activity (`Killing_the_host_mid_activity_and_restarting_relaunches_the_activity_and_advances_the_entity`). WorkflowCore itself stays in memory. |

### Judge steps and where they come from

| Step | Ported from | Emits |
| :--- | :--- | :--- |
| `ValidateDocumentStep` | `IntentReader`, `SpecReader`, `PlanReader`, `ReviewReader`, `CrossChecker`, the embedded schemas, `PlanBaseCheck`, `PlanPathRules` | `<doc>.drafted` or `<doc>.invalid` with problems |
| `CommitDocumentStep` | `DocumentCommitter` | `<doc>.committed` |
| `ReconcileStep` (run by every Kata step and judge that depends on an accepted document) | new | `<doc>.changedAfterAccept` |
| `RequestRunStep` (the entry activity of each Kata step) | `WorkflowBriefs` | no event: the run request, as payload |
| `ReleaseRepositoriesStep`, `ClaimRepositoriesStep` | `holds` in `kata-sdlc` | no event |
| `JudgeScaffoldStep` | new | `scaffold.passed` or `scaffold.failed` |
| `JudgeRedStep`, `JudgeGreenStep` | `TaskEvaluator`, `RedGreenPolicy`, `TestOnlyPolicy`, `NoTestPolicy`, `RedClassifier`, `BuildLogWriter` | `red.observed`, `task.passed`, `task.failed` |
| `RunChecksStep` | `EventRunner` (`build.finish`), `HookConfig`, `CheckRunner`, `Baseline/` | `checks.passed`, `checks.failed`, `checks.failedOnBase` |
| `RecordReviewStep` | `ReviewReader`, the review commit | `review.clean`, `review.findings`, `review.high` |
| `PublishStep` | `ChangeDoneStep`, `Publisher`, `IPullRequestClient` | `publish.succeeded`, `publish.failed` |

The process-isolation rules move unchanged: commands run without a shell from an allow list, secrets are stripped from child environments, and push credentials are given only to the publish step's `git push`.

These steps ship as a package, `Hoshin.Workflows`, with an `AddHoshinWorkflows()` extension on Shokunin's `IShokuninBuilder` that registers each step through `AddStep<TStep>(logicalName)` (v0.2.0). The track definitions and the activity workflow definitions ship with it and are published to the host's definition catalog, which registers the workflows in WorkflowCore on every start. Shokunin itself gains no Hoshin code.

### Skills

A skill's instructions work anywhere, but its output is Hoshin's document format (JSONC front matter, record blocks, Gherkin scenarios, plan task blocks), and outside the statechart nothing validates it. A skill is therefore reusable only together with a way to check what it wrote.

Every agent step receives three inputs, each with one owner (rule R1):

| Input | Says | Owner |
| :--- | :--- | :--- |
| Skill | How to do the work | `skills/<name>/procedure.md`, the only copy |
| Brief | This change, this task, these files | A step in `Hoshin.Workflows` (today's `WorkflowBriefs`) |
| Run-spec | What is allowed | Kata (`crates/kata-sdlc/src/permissions.rs`) |

A skill never says what is allowed or what happens next; those belong to the run-spec and the statechart. A skill that states either works in only one system.

**Packaging.** `packaging/package.ps1` builds a plugin that contains only skills: today's Claude Code bundle without `hooks/`, `lib/` and `roles/` (`roles/` exists only so the hooks can inject procedures). Kata's run-spec already requires the `hoshin` plugin and names the skill in its task line, so a Kata step and a person in plain Claude Code load the same procedure from the same plugin.

**Checking output outside the statechart (the engineer's decision).** The plugin ships a small `hoshin check <document>` command built on the same validator the judge steps use (`Documents/` readers, `CrossChecker`, the embedded schemas). Each skill that writes a document ends with: if `hoshin check` is available, run it on the document and fix what it reports. Inside the statechart the judge step remains the authority; the check only saves a failed attempt.

**Changes to the procedures:**

1. `plan` and `fix` stop dispatching a subagent to review the plan. Plan review becomes its own skill, `plan-review`, which the statechart runs as a step and a person can invoke directly. This removes the dependency on a harness that can start subagents.
2. `implement` splits into `scaffold`, `write-tests` and `implement`. `implement` treats the task's tests as read-only.
3. `plan` gains a signatures section: the public members each task's scaffold step writes.
4. `plan` asks the engineer for direction and confirms an outline. In a run that may not ask, the brief says to make the call and record it in the plan instead.
5. Skills that open with "the brief you receive" say what to do without one: ask for the task, or read it from the named document.

**Deleted:** the nine workflow-control skills (`build`, `accept`, `decline`, `done`, `reopen`, `override`, `retry`, `abandon`, `setup`) and the CLI commands that exist only to serve them. In the statechart those actions are events.

### What happens to Hoshin's code

Rough sizes from the source tree on 2026-12-02; the exact line through `Events/` has not been drawn.

| Part | Approximate lines | Fate |
| :--- | :--- | :--- |
| Orchestration: `WorkflowEngine`, `WorkflowRunner`, `WorkflowState*`, `WorkflowBriefs`, `WorkflowGate`, `WorkflowProgress`, `WorkflowEventBridge`, the `Driver`, sequencing in `Events/`, `Hoshin.Cli` hooks and guard, `Hoshin.Agents` | 7,000 to 8,000, plus tests | Replaced by the statechart and workflow definitions, then deleted |
| Capability: `Documents/`, `Red/`, `RedClassifier`, verdict policies, `CheckRunner`, `Baseline/`, `Publisher`, `Changes/`, `Git/`, `Workspace/` | about 13,000 | Kept, wrapped as Shokunin steps |
| `RedWorktree` and the worktree support behind it (`IGitWorktrees`) | small | Deleted: Red is observed in place against the stubs |
| Workflow-control skills (9) | small | Deleted |
| Work skills (7), plus new `scaffold`, `write-tests` and `plan-review` | small | Kept and changed as described in "Skills" |
| CLI | part of `Hoshin.Cli` | Reduced to `hoshin check <document>`, shipped with the skills plugin |

## Risks

1. **Two stores of state.** The entity row can drift from git. Mitigated by "Git wins". If any judge step skips the reconcile check, a drifted plan can be built.
2. **Flat charts only.** The task loop is a cycle of entity states over `taskIndex`, which the judge activities write (ADR-0020). Parallel builds across repositories have no place yet: one entity is in one state at a time.
3. **A cold agent session per step.** Three Kata runs per task means 18 sessions for a six-task plan, each reading the code again. Strongest isolation, highest cost in time and tokens. Measured in the prototype on a tiny repository with Sonnet 5.5: about $0.33 and 65 s of Kata time per task (scaffold $0.09, write tests $0.12, implement $0.12), so about $2 and 7 minutes for six tasks; skipping scaffold on tasks with no signatures saves about a quarter. The reading cost on a real codebase grows with what each run has to read, and was not measured.
4. **Hosting.** The endpoints the Workbench needs (`POST /v1/entities/{id}/commands`, `GET /v1/entities`, `GET /v1/commands/{id}`) run on the FileSystem store with local authorization since satish-krishna/shokunin#70. Two consequences for Hoshin. A host that stops mid-activity relaunches the activity on start, so every judge step must be idempotent on its work id and start `HEAD`, as "Three kinds of step" already requires; a judge that is not will commit twice. And Shokunin's own `Id_ordering_is_byte_order_not_locale_order` and `Id_sort_is_byte_order_on_every_provider` tests fail on Windows because NTFS folds case, so two entity or command ids that differ only in case are the same file there: correlation keys and entity ids must be generated lowercase.
5. **A lost or doubled completion.** Covered by "Kata runs in the Workbench": the outcome is kept on disk until acknowledged, intake is idempotent, and the judge step reads git, not the outcome.
6. **Two orchestrators during the cut.** Until the moved parts of `kata-sdlc` are deleted, the Workbench can still sequence a change. Covered by "The Workbench": switched off for the prototype's change, deleted once it passes.
7. **A lock made of two entity types.** "One change per product repository" is the first cross-entity rule this host carries. A missed release locks a repository; the holder check on each claim is the backstop. A claim or release that lands while the repository entity is working is held until it settles (#72 item 4), so it is never lost. Changes queue behind each other in a repository, so a long build delays every other change there; that is the engineer's rule, accepted.
8. **Shokunin has carried no real workload.** Its roadmap calls it test-proven, not workload-proven, and Hoshin would be its first real consumer. Expect the binding model, intake and FileSystem store to need changes during the prototype, and budget for them. The four correctness issues the 2026-11-29 proposal blocked on are closed, but the per-entity lock's regression test still carries the `Flaky` trait; the prototype's crash test is the first check that matters for Hoshin. The prototype passed it: a host killed mid-judge relaunched the judge on start and committed once. It also found four runtime limits, filed as satish-krishna/shokunin#72.
9. **The design waits on Shokunin.** It assumes all four items of #72 ("What Hoshin needs from Shokunin's runtime"). Until they ship, Hoshin's build-out does not start. If one is declined, its workaround from that table goes into the chart: about a third more states for items 2 and 3, a retry protocol in every sender for item 4, and only the Workbench's restart scan, with no deadline in the host, for item 1. Item 1 is the one whose absence leaves a correctness gap rather than extra states.
10. **Personal settings reach the agent.** Unless runs are bare, the engineer's own hooks, effort setting and output style apply to every Kata step ("Enforcement per step").

## First step

**Result (2026-12-03).** The prototype ran and passed all seven conditions of its hand-over; `prototypes/hoshin-on-shokunin/README.md` records the evidence, the cost per step and fourteen findings, and this revision folds them in. One gap remains: a console driver stood in for the Workbench, and the question in the draft run was answered through the driver's inbox, not by the engineer in the Workbench. The Workbench half of this design (streaming, questions, the `kata-sdlc` cut) is therefore unproven. Next: satish-krishna/shokunin#72 lands, then the light track is built on it with the real Workbench, which also re-proves the chart in its #72 shape (one state per Kata step, release on entry to `done`, `stopped` and decision states).

The prototype is specified in its own hand-over document, `2026-12-03-shokunin-poc-design.md`. It changes no existing code: it lives in `prototypes/hoshin-on-shokunin/` outside `src/`, composes Shokunin's host as it is, and uses a throwaway console driver in place of the Workbench, so the Workbench changes below wait until the prototype passes. The list below is the original outline it refines.

Do not port anything yet. Prove the design on the light track:

1. Write `change.statechart.json` for the light track only: `plan`, `planDecision`, `build`, `review`, `publish`, `done`.
2. Implement two judge steps by wrapping the existing `DocumentCommitter` and `RedGreenPolicy`.
3. Write `Hoshin.Host` on Shokunin's FileSystem provider, and teach the Workbench to start it, run a requested Kata run and submit `kata.done` as a command.
4. Run one real small fix through the Workbench.

The prototype passes when:

- the fix reaches `done` with the same commits Hoshin makes today;
- the plan run streams in the Workbench, asks one question there and receives the answer;
- editing `plan.md` by hand after acceptance sends the change back to `planDecision`;
- closing the Workbench during a Kata step and opening it again leads to a fresh run that continues from git, with no duplicate commits;
- killing the Workbench after a run ends but before `kata.done` is acknowledged leads to the outcome being published on the next start, and the change moving on once.

If any of these fails, revise this design before going further. Until the prototype exists, no new work goes into Hoshin's hooks, guard or driver.

## Open questions

- How the Workbench learns of a new run request: polling `GET /v1/entities` and reading each waiting entity (works today; the prototype's driver did it every 2 s), or a push channel Shokunin does not have.
- Whether the scaffold check ("every body only throws") can be language-neutral, or needs a check per language. On the light track it rarely arises: in the prototype every task changed an existing method body and scaffold had nothing to write in all eight runs.
- Whether multi-repository changes are in the first release, or follow once both tracks work for one repository.
- Where the decision is finally recorded: a Shokunin ADR, as the 2026-11-29 proposal suggested, or a Hoshin ADR, since Hoshin's code no longer goes into Shokunin.
