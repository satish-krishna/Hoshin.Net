# Hoshin as a Shokunin statechart (design)

Status: direction agreed by the engineer on 2026-12-02. Not approved for building. The light-track prototype in "First step" decides whether the rest goes ahead. This document describes a proposed architecture, not current behavior; `DESIGN.md` still owns how Hoshin works today.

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
- **The work skills stay reusable.** Intent, spec, plan, context, review, fix, implement (and the new scaffold, write-tests and plan-review procedures) describe how to do the work and carry no workflow mechanics. The workflow-control skills (build, accept, decline, done, reopen, override, retry, abandon, setup) are dropped; the statechart is the workflow.
- **Skill output is checkable outside the statechart.** The skills plugin ships a `hoshin check <document>` command on the judge steps' validator ("Skills").

## Approaches considered

- **A. Replace the guard with deny rules in the settings file.** Rejected. A deny rule in a shared `settings.json` applies to every session in the repository, has no step awareness, and returns a generic message. It also does not stop shell writes such as `python -c` on a protected path.
- **B. Keep the hook harnesses and slim the guard.** Deleting the step-aware rules (they duplicate verdict checks) and keeping a static list removes about 700 lines of source and 1,050 lines of tests. Correct, but it removes about 3% of Hoshin and leaves the orchestration in place.
- **C. Run on the Microsoft Agent Framework host.** Its scoped tools give step-precise enforcement without a guard. Rejected: the engineer runs Hoshin through Kata, not MAF.
- **D. Hoshin as a Shokunin statechart (picked).** Orchestration becomes data, the guard disappears, and each step gets exact permissions. Costs a port and adds two risks described below: a second store of state next to git, and live interactive sessions inside a durable host.

## Relation to the 2026-11-29 proposal

| Topic | 2026-11-29 proposal | This design | Why |
| :--- | :--- | :--- | :--- |
| Orchestration in Shokunin, capability as steps | Yes | Same | Agreed |
| One statechart definition per track (`hoshin-full`, `hoshin-light`) | Yes | Adopted | A new track is a new definition, not a guard on shared states |
| Explicit `stopped`, `rejected` and `abandoned` states with `reopen`, `abandon` and `build` exits (REAL-RUN-1 F4) | Yes | Adopted | A missing exit is visible in the definition |
| Attempt counter reset when a task's state is entered from outside the retry loop (REAL-RUN-1 F7) | Yes | Adopted | Correcting the plan mid-build must not burn attempts |
| Who runs the agent | A harness (Claude Code plugin with thin hooks, Kata, MAF) fetches the work and posts `work.submitted`; the state parks until then | A Kata step: the state's activity launches a Kata run and waits for `kata.done` | The engineer decided Hoshin runs only through Kata; no hook path and no MAF host |
| The guard | Stays, smaller, reading the entity's state and the work's scope | Gone; a static deny list per Kata run-spec, with judge steps as the enforcement | The engineer decided on static deny lists; each Kata step is its own session, so a fixed list per step is exact |
| Where Hoshin's steps live | A module inside the Shokunin repository (`Shokunin.Modules.Hoshin`) | A package outside Shokunin (`Hoshin.Workflows`), consumed by a Shokunin host the way `Kata.Workflows` is | Shokunin #68 (2026-12-02) moved the Kata and Triage steps out "so Shokunin remains domain-agnostic" |
| Accepted-document pins (`source_*_commit`) | Kept as a record; "they no longer gate anything; the state does" | They gate: every judge step reconciles the entity with git, and drift sends the change back to the document's decision state | The engineer decided git wins |
| Who writes tests | The implementer, test first | A test step writes them from the spec against signatures the plan defines; the implementer may not change them | The engineer's decision, to stop tests being written to fit the code |
| Hosting | Local Docker with Postgres and Keycloak | The FileSystem-backed desktop host registration (Shokunin #67, after the proposal) | Running Hoshin should not require Docker |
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
| `accepted.intent`, `accepted.spec`, `accepted.plan` | The commit at which each document was accepted |
| `tasks` | Task ids, order and status summary, for the build workflow and the Workbench |
| `pendingQuestion` | A question an interactive Kata step is waiting on, if any |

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
    planDecision --> build: plan.accepted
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
    stopped --> build: build
    stopped --> plan: reopen
    stopped --> abandoned: abandon
    intentDecision --> rejected: intent.rejected
    done --> [*]
    abandoned --> [*]
    rejected --> [*]
```

This is the full track (`hoshin-full`). The light track (`hoshin-light`) is a second definition that starts at one drafting state for the combined intent, spec and plan, one decision state that accepts all three, then the same build half. Every drift event (`*.changedAfterAccept`) routes to the decision state of the document that changed; only one is drawn above. `review.high` stops the change, and the engineer's `build` event with instructions sends it back to `build`, as `/hoshin:build <instructions>` does today.

The attempt counter advances when a failed task is retried inside the build workflow, and resets when `build` is entered from `stopped`, `planDecision` or `buildStuck`. That reset is the fix for REAL-RUN-1 F7.

### Three kinds of step

- **Kata step.** One `kata-launch` running one agent session with one work skill, one brief and a run-spec holding that step's deny list. Its outcome is the Kata run's exit and diff.
- **Judge step.** A deterministic C# step from Hoshin's library, a `SchemaStep<TInput, TOutput>` constructed through DI (ADR-0026). It validates and commits a document, observes Red or Green, runs checks, or publishes, then emits a named outcome event for the chart to route on (ADR-0016's semantic outcome events). Judge steps read git, never trust the entity alone. Activity launch is at least once (ADR-0014), so a judge that commits is idempotent on its work id and the attempt's start `HEAD`. A judge that runs builds and tests runs as an activity, never inside the dispatcher's transition (ADR-0023).
- **Decision state.** A state with no activity that waits for an event published through the intake edge: `plan.accepted`, `baseline.approved`, `task.overridden`. It may carry a deadline (ADR-0019). The Workbench, a CLI or another client publishes the event; there is no second code path for human decisions.

### The build workflow

A flat statechart cannot hold one state per task (ADR-0015 defers hierarchy), so the `build` state's activity is a Shokunin workflow that loops over the plan's tasks. Plan tasks are ordered, and `ForEach` fans out in parallel (ADR-0011), so the loop is a `While` over a task index.

```mermaid
flowchart TB
    W{"While: next task index < task count"} --> S[Kata: scaffold<br/>may edit: the task's production files]
    S --> JS[Judge: compiles, every body throws]
    JS --> T[Kata: write tests from the spec<br/>may edit: test files only]
    T --> JR[Judge: Red at runtime against the stubs]
    JR --> I[Kata: implement<br/>may not edit: the task's tests]
    I --> JG[Judge: Green, tests unchanged since Red,<br/>test commit then implementation commit]
    JG -->|passed| W
    JG -->|failed| R{Bounded retry, ADR-0008}
    R -->|attempts left| I
    R -->|exhausted| X[Emit build.exhausted]
    W -->|all tasks done| OK[Emit build.succeeded]
```

What each judge checks:

- **Scaffold:** the diff touches only the production files the plan names for the task, the code compiles, and every new member body only throws. If proving "only throws" needs a parser per language, stop and reconsider before building it for more than one language.
- **Red:** the test step's diff touches only test paths, the tests compile against the stubs, and each test fails at runtime. A compile failure is not Red.
- **Green:** the implement step's diff does not touch any test file fixed at Red, and does not touch a test file owned by an earlier accepted task. The task's test command passes on the working tree and again at the committed head. Then the existing two-commit split (`test`, then the work type) applies.

### Enforcement per step

Each Kata step's run-spec carries a fixed deny list for that step. Kata already builds per-run lists in `crates/kata-sdlc/src/permissions.rs` (push, `gh`, `git remote`, other repositories, other documents of the change, the parse cache, other copies) and removes GitHub tokens from build and review runs. These rules move there or to a single owner Kata and Shokunin both read:

- Rules the current guard has and Kata's list lacks: `--no-verify`, `core.hooksPath`, git aliases defined inline, `baseline approve` and `baseline retake`, `.git/hooks`, `.claude/settings*`, `.git/hoshin`, `.hoshin.json`, `intent/**/hooks`, `change.jsonc`.
- Credentials, not just tokens: on Windows, Git Credential Manager or an SSH key authenticates `git push` even with the GitHub token variables removed, and `Bash(git push:*)` is a prefix match that `git -C . push` gets past. Each run gets an empty credential helper and `GIT_SSH_COMMAND=false`, so a push fails however it is spelled.
- Shokunin must reach these rules without a second copy. Kata exposes them, for example `kata sdlc spec --change <change> --kind <step> --repo <repo>` printing the run-spec, and `Kata.Workflows` calls it. Rewriting `permissions.rs` in C# would give two copies that drift (rule R1).

Deny lists keep honest agents on track. They do not stop a shell command that writes to a protected path in a way no pattern anticipates. The judge steps are the enforcement: every protected fact is checked on the diff or the hashes after the step, as in the build workflow above and in "Git wins" below.

### Git wins

The entity stores where the change is; git stores the facts. Every judge step that depends on an accepted document first checks that the document at the change's head still matches the commit recorded in `accepted.*`. If not, it emits `<document>.changedAfterAccept` and the chart returns to that document's decision state. Judge steps that write (commits, verdicts) are idempotent against git: running one again after a crash finds its work already done and emits the same outcome.

Hoshin's run state in `.git/hoshin` (ledger, verdicts) is hashed before each Kata step and compared after it. A change the Hoshin library did not make fails the step. This replaces `GuardTamperingProtection.DetectMissingRunMarkerTampering`.

### Interactive Kata steps

Kata already carries questions: the agent's `ask_user` reaches Kata's engine over the `kata-ask` MCP bridge, comes out as an `ask.*` event on stdout, and the answer goes back on the engine's stdin (`crates/kata-core/src/ask.rs`). `Kata.Workflows`' `InProcessKataLauncher` currently closes stdin, so a headless question exits with code 123. The change in `Kata.Workflows`:

- **Question out:** the launcher turns an `ask.*` event into a Shokunin event carrying the run's correlation key, and the entity's `pendingQuestion` is set. The entity stays in its current state; a pending question is data, not a state (ADR-0019).
- **Answer in:** the launcher keeps stdin open, listens for `kata.answered` with the same correlation key, and writes the reply to Kata's stdin.
- **Timeout:** the run-spec's `answer_timeout_secs` expires, Kata exits with 123, and the step emits `<state>.timedOut` for the chart to route.
- **Who may ask:** a flag on each Kata step in the chart, not in the skill. Intent, spec and plan may ask. Scaffold, tests and implement may not; their `ask_user` fails at once and becomes `task.blocked`, routed to `buildStuck`. A build task should not stop overnight waiting for an answer.
- **The Workbench reads questions from the entity's projection** (ADR-0034), not from Kata's event stream.

An interactive session is a live process on the Shokunin host, and a host restart kills it. That is accepted: because git wins and judge steps are idempotent, a killed run is a failed activity. The state is entered again, a fresh run starts, and it continues from what the documents and commits show. No attempt is made to make a live session durable.

### Judge steps and where they come from

| Step | Ported from | Emits |
| :--- | :--- | :--- |
| `ValidateDocumentStep` | `IntentReader`, `SpecReader`, `PlanReader`, `ReviewReader`, `CrossChecker`, the embedded schemas, `PlanBaseCheck`, `PlanPathRules` | `<doc>.drafted` or `<doc>.invalid` with problems |
| `CommitDocumentStep`, `RecordAcceptanceStep` | `DocumentCommitter` | `<doc>.committed`, `<doc>.accepted` |
| `ReconcileStep` (run by every judge that depends on an accepted document) | new | `<doc>.changedAfterAccept` |
| `JudgeScaffoldStep` | new | `scaffold.passed` or `scaffold.failed` |
| `JudgeRedStep`, `JudgeGreenStep` | `TaskEvaluator`, `RedGreenPolicy`, `TestOnlyPolicy`, `NoTestPolicy`, `RedWorktree`, `RedClassifier`, `BuildLogWriter` | `red.observed`, `task.passed`, `task.failed` |
| `RunChecksStep` | `EventRunner` (`build.finish`), `HookConfig`, `CheckRunner`, `Baseline/` | `checks.passed`, `checks.failed`, `checks.failedOnBase` |
| `RecordReviewStep` | `ReviewReader`, the review commit | `review.clean`, `review.findings`, `review.high` |
| `PublishStep` | `ChangeDoneStep`, `Publisher`, `IPullRequestClient` | `publish.succeeded`, `publish.failed` |

The process-isolation rules move unchanged: commands run without a shell from an allow list, secrets are stripped from child environments, and push credentials are given only to the publish step's `git push`.

These steps ship as a package, `Hoshin.Workflows`, with an `AddHoshinWorkflows()` registration and a `HoshinStepTypes.All` map, the same shape as `Kata.Workflows` (`kata/dotnet`). The track definitions ship with it and are published to the host's definition catalog. Shokunin itself gains no Hoshin code.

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
| Capability: `Documents/`, `Red/`, `RedWorktree`, `RedClassifier`, verdict policies, `CheckRunner`, `Baseline/`, `Publisher`, `Changes/`, `Git/`, `Workspace/` | about 13,000 | Kept, wrapped as Shokunin steps |
| Workflow-control skills (9) | small | Deleted |
| Work skills (7), plus new `scaffold`, `write-tests` and `plan-review` | small | Kept and changed as described in "Skills" |
| CLI | part of `Hoshin.Cli` | Reduced to `hoshin check <document>`, shipped with the skills plugin |

## Risks

1. **Two stores of state.** The entity row can drift from git. Mitigated by "Git wins". If any judge step skips the reconcile check, a drifted plan can be built.
2. **Flat charts only.** Parallel builds across repositories and the task loop live inside the build workflow, not as states. Whether `While` works with `waitFor` inside its body is unverified.
3. **A cold agent session per step.** Three Kata runs per task means 18 sessions for a six-task plan, each reading the code again. Strongest isolation, highest cost in time and tokens. Measure one real task before fixing the plan format around it.
4. **Hosting.** Hoshin is a library and a CLI today. Shokunin's service needs Postgres and Keycloak; the FileSystem-backed desktop host registration (Shokunin #67) is the target for local use.
5. **Live sessions in a durable host.** Covered by "Interactive Kata steps": accepted, because a killed run restarts from git.
6. **Shokunin has carried no real workload.** Its roadmap calls it test-proven, not workload-proven, and Hoshin would be its first real consumer. Expect the binding model, intake and FileSystem store to need changes during the prototype, and budget for them. The four correctness issues the 2026-11-29 proposal blocked on are closed, but the per-entity lock's regression test still carries the `Flaky` trait; the prototype's crash test is the first check that matters for Hoshin.

## First step

Do not port anything yet. Prove the design on the light track:

1. Write `change.statechart.json` for the light track only: `plan`, `planDecision`, `build`, `review`, `publish`, `done`.
2. Implement two judge steps by wrapping the existing `DocumentCommitter` and `RedGreenPolicy`.
3. Add the question-and-answer path to `Kata.Workflows`' launcher.
4. Run one real small fix on the FileSystem desktop host.

The prototype passes when:

- the fix reaches `done` with the same commits Hoshin makes today;
- the plan run asks one question and receives its answer through `kata.answered`;
- editing `plan.md` by hand after acceptance sends the change back to `planDecision`;
- killing the host during a Kata step and restarting it leads to a fresh run that continues from git, with no duplicate commits.

If any of these fails, revise this design before going further. Until the prototype exists, no new work goes into Hoshin's hooks, guard or driver.

## Open questions

- Where the shared permission rules live: in `kata-sdlc` behind a CLI entry point (preferred), or in a separate document both products read.
- Whether intent writing runs as a Kata step with interactive questions or stays an interactive Workbench session that ends at `intentDecision`.
- Whether the scaffold check ("every body only throws") can be language-neutral, or needs a check per language.
- Whether multi-repository changes are in the first release, or follow once both tracks work for one repository.
- Where the decision is finally recorded: a Shokunin ADR, as the 2026-11-29 proposal suggested, or a Hoshin ADR, since Hoshin's code no longer goes into Shokunin.
