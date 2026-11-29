# Proposal: Hoshin as steps and tracks on Shokunin

**Status:** proposal, 2026-11-29. Nothing here describes current behavior; `DESIGN.md` still owns that. If accepted, the design moves to the Shokunin repository as an ADR and this file is kept as the record of how it was reached.

## 1. Summary

Rebuild Hoshin inside the Shokunin repository. Each Hoshin step (validate a spec, judge a Red/Green attempt, run checks, publish) becomes a Shokunin workflow step, and each track (full, light) becomes a Shokunin statechart definition. A change is a Shokunin entity. Human decisions and agent submissions are events posted through Shokunin's command intake. The Claude Code plugin keeps its skills and becomes a thin client of the Shokunin API.

What Hoshin keeps is the part that is genuinely Hoshin: document validation (Gherkin and schemas), Red/Green judging, library-owned commits, `build.finish` checks, review and publishing. What it hands to Shokunin is the part every workflow product needs and Hoshin wrote by hand: the state machine, gating, retry caps, the ledger, session ownership and the audit history.

## 2. Why

### 2.1 Hoshin's state machine is hand-written, and it is where the run failed

About 4,000 of Hoshin.Net's 26,000 product lines exist to decide what happens next and who may do it: `WorkflowEngine`, `WorkflowGate`, `WorkflowState*`, `ChangeState`, `FixState` (the light track's 8-row table), `Schedule`, the ledger and its paths, `StepAdvancer`, and on the hook side `StopCounterStore`, `HookRunResolver`, `HookSessionScope`, `TurnState`, `StartHandler` and `StopHandler`. A new track, or a new way out of a state, is a code change across several of these.

The first real run (`docs/review/REAL-RUN-1.md`, against Shokunin's own issue #45) hit this directly:

| Finding | Root cause | Under this proposal |
|---|---|---|
| F2: a crashed session locks its change for 24 hours | Session ownership in `run.json` | Gone. Shokunin serializes events per entity with a lock; there is no session owner to expire. |
| F4: a stopped change has no exit; `reject` refuses it and `change remove` refuses it | Exits are code paths in `FixState`, `ChangeState` and the CLI | `stopped` is a state in the definition, with `reopen` and `abandon` transitions. A missing exit is visible in the definition. |
| F7: correcting the plan mid-build burns the task's attempts | Attempt counts live in the ledger, outside the transition that reopens the plan | Re-entering `drafting-plan` resets the counter as part of the transition. |
| F3, F5: the guard refuses legitimate edits | Policing the harness | Unchanged in kind, smaller in scope (§6.3). |
| F6, F8: test-only tasks, where a test command runs | Step logic | Unchanged; these move with the steps and are fixed there. |

### 2.2 Shokunin already has the model

Shokunin's statechart runtime (ADR-0015 to ADR-0034) is built on the rule that "everything is an event": entering a state runs its activity, the activity emits a named outcome event, and the machine routes on it. A human-gated transition differs from an automated one only in who publishes the event (ADR-0019). That is Hoshin's workflow exactly: an agent drafts, a person accepts, the library judges.

| Hoshin need | Shokunin mechanism |
|---|---|
| A change with a current state | An entity in `IEntityStore`, one row, the single source of truth for state (ADR-0015, ADR-0018) |
| Full track, light track | Statechart definitions, versioned in the definition catalog; an entity pins the version it was created against (ADR-0016, ADR-0031) |
| A step | A state's `activity`: a JSON workflow of `SchemaStep<TInput,TOutput>` steps, DI-constructed (ADR-0026) |
| "Is this skill allowed now?" | Whether the current state accepts the event, plus JMESPath `when` guards (ADR-0017) |
| Accept, decline, reopen, reject | Events through `POST /v1/entities/{id}/commands`, idempotent on a client command id (ADR-0033) |
| Agent work in progress | A state parked waiting for a `*.submitted` event, the same park as `waitFor` (ADR-0014) and human gates (ADR-0019) |
| Retry caps | `onError` with `maxRetries` and `onExhausted` for step faults (ADR-0008, ADR-0009); guards on an attempt counter for judged attempts |
| A gate nobody acts on | `deadline: { after, emit }` on the state (ADR-0019) |
| History of a change | `GET /v1/entities/{id}/transitions`, written atomically with each transition (ADR-0022) |
| Status for Kata and dashboards | `GET /v1/entities` with filters on type, state and status (ADR-0034) |

### 2.3 The light track becomes data

The light track stays exactly as designed: one engineer-driven pass that drafts intent, spec and plan, one acceptance for all three, one repository, no business-rule changes, at most three tasks. What changes is that it is a second definition file instead of a second state machine in code. A new track (hotfix, docs-only, spike) is a new definition, not new engine code.

## 3. Architecture

```mermaid
flowchart TB
    subgraph Harness["Harnesses and clients"]
        CC["Claude Code plugin<br/>skills + thin hooks"]
        KATA["Kata Workbench"]
        MAF["Agent Framework host"]
    end

    subgraph Service["Shokunin service (Shokunin.Host)"]
        INTAKE["Command intake<br/>POST /v1/entities/{id}/commands"]
        QUERY["Query surface<br/>GET /v1/entities, /transitions"]
        HAPI["Hoshin endpoints<br/>GET /v1/hoshin/changes/{id}/work"]
        subgraph Engine["Shokunin.Statecharts + Shokunin.Workflows"]
            DISP["StatechartDispatcher<br/>per-entity lock, seq fence"]
            ACT["Activity workflows"]
        end
        subgraph Module["Shokunin.Modules.Hoshin"]
            STEPS["Steps: validate, commit,<br/>judge Red/Green, checks, review, publish"]
            DOCS["Domain: document readers,<br/>Gherkin, schemas, CrossChecker"]
        end
    end

    GIT[("Product repositories<br/>git working trees")]
    STORE[("Entity store<br/>Postgres")]

    CC --> INTAKE
    CC --> HAPI
    KATA --> INTAKE
    KATA --> QUERY
    MAF --> INTAKE
    INTAKE --> DISP
    DISP --> STORE
    DISP --> ACT
    ACT --> STEPS
    STEPS --> DOCS
    STEPS --> GIT
```

### 3.1 Where the code lives in Shokunin

A new module, following the layout of `Shokunin.Modules.Workflows` and the rules in ADR-0028 and ADR-0031 (`SK0004` to `SK0008`):

- `service/src/Shokunin.Modules.Hoshin/Domain/` — pure Hoshin rules: document models and readers, `SpecReader` (Gherkin), the schema validator and the 8 schemas, `CrossChecker`, `PlanTaskKind`, `RedClassifier`, `ScopeRules`. Ported from `Hoshin.Workflow/Documents`, `Changes` and `Engine` with their tests. No workflow-core, no Newtonsoft.
- `service/src/Shokunin.Modules.Hoshin/Infrastructure/` — the `SchemaStep` subclasses (§4), plus the ports they need: `IGitRunner` and its role interfaces, `IAllowListedCommandRunner`, `IPullRequestClient`, `IFileSystem`. Ported from `Hoshin.Workflow/Git` and the `Engine` evaluators.
- `service/src/Shokunin.Modules.Hoshin/Transport/` — the few Hoshin-specific endpoints (§5.2), each a `ResultEndpoint` with declared policies (`SK0001`, `SK0003`, `SK0009`).
- `service/src/Shokunin.Modules.Hoshin.Contracts/` — the narrow surface other modules may use.
- `service/src/Shokunin.Modules.Hoshin/Definitions/` — the track statecharts and activity workflows as JSON, published to the definition catalog at boot.

Steps translate at their boundary between Shokunin's `JObject` data and the domain's `System.Text.Json` and record types, so the domain stays free of Newtonsoft.

### 3.2 State: git for documents, the entity store for position

Hoshin's documents, build logs and reviews stay committed in git; they are what people read and what the PR carries. The entity store holds only where the change is: its state, the pinned definition version, and small working data (current task id, attempt count, repository, the last verdict summary). Today's `.git/hoshin` ledger, `run.json` and `step.json` are retired.

The rule carried over from Hoshin.Net: if the committed build log and the entity data disagree on which tasks are complete, the build log wins, and the disagreement is reported once. The `judge-attempt` step reads the build log, not the entity, when deciding what remains.

## 4. Steps

Each step is a `SchemaStep<TInput,TOutput>` registered in DI. Activity workflows chain them and end with an outcome step that writes `{ event, payload }` into the workflow data, which `ActivityOutcomeDispatcher` routes back to the entity.

| Step | Ported from | Emits |
|---|---|---|
| `IssueWorkStep` | `WorkflowBriefs`, role procedures | `work.issued` (records the brief and scope the harness fetches) |
| `ValidateDocumentStep` | `IntentReader`, `SpecReader`, `PlanReader`, `ReviewReader`, `CrossChecker`, `EmbeddedSchemaValidator` | `doc.valid` / `doc.invalid` with problems |
| `CheckPlanAgainstBaseStep` | `PlanBaseCheck`, `PlanPathRules` | folded into `doc.valid` / `doc.invalid` for plans |
| `CommitDocumentStep` | `DocumentCommitter` | `doc.committed` |
| `RecordAcceptanceStep` | `IDocumentCommitter.Accept*` | `doc.accepted` |
| `JudgeAttemptStep` | `TaskEvaluator`, `RedGreenPolicy`, `TestOnlyPolicy`, `NoTestPolicy`, `RedWorktree`, `BuildLogWriter` | `task.passed` / `task.failed` / `tasks.complete` |
| `RunChecksStep` | `EventRunner` `build.finish`, `HookConfig` | `checks.passed` / `checks.failed` |
| `RecordReviewStep` | `ReviewReader`, review commit | `review.clean` / `review.high` |
| `PublishStep` | `ChangeDoneStep`, `PullRequestClient` | `published` / `publish.failed` |

The process-isolation rules move unchanged: commands run without a shell from an allow list, with model API keys and secrets stripped from the environment, and push credentials only on `git push`.

## 5. Tracks

### 5.1 The light track

```json
{
  "entityType": "hoshin-light",
  "version": 1,
  "dataSchema": {
    "type": "object",
    "properties": {
      "system": { "type": "string" },
      "change": { "type": "string" },
      "repo": { "type": "string" },
      "attempt": { "type": "integer" },
      "maxAttempts": { "type": "integer" }
    },
    "required": ["system", "change", "repo"]
  },
  "initial": "drafting",
  "states": {
    "drafting":          { "activity": "hoshin-issue-fix-docs",
                           "on": { "work.submitted": [ { "to": "validating" } ] } },
    "validating":        { "activity": "hoshin-validate-and-commit-fix-docs",
                           "on": { "doc.committed": [ { "to": "awaiting-accept" } ],
                                   "doc.invalid":   [ { "to": "drafting" } ] } },
    "awaiting-accept":   { "deadline": { "after": "2.00:00:00", "emit": "accept.overdue" },
                           "on": { "accepted":       [ { "to": "implementing" } ],
                                   "revise":         [ { "to": "drafting" } ],
                                   "rejected":       [ { "to": "rejected" } ],
                                   "accept.overdue": [ { "to": "awaiting-accept" } ] } },
    "implementing":      { "activity": "hoshin-issue-task",
                           "on": { "work.submitted": [ { "to": "judging" } ] } },
    "judging":           { "activity": "hoshin-judge-attempt",
                           "on": { "task.passed":    [ { "to": "implementing" } ],
                                   "tasks.complete": [ { "to": "checking" } ],
                                   "task.failed":    [ { "when": "data.attempt < data.maxAttempts", "to": "implementing" },
                                                       { "to": "stopped" } ] } },
    "checking":          { "activity": "hoshin-run-checks",
                           "on": { "checks.passed": [ { "to": "reviewing" } ],
                                   "checks.failed": [ { "to": "implementing" } ] } },
    "reviewing":         { "activity": "hoshin-issue-review",
                           "on": { "review.clean": [ { "to": "awaiting-approval" } ],
                                   "review.high":  [ { "to": "stopped" } ] } },
    "awaiting-approval": { "on": { "approved": [ { "to": "publishing" } ],
                                   "declined": [ { "to": "implementing" } ] } },
    "publishing":        { "activity": "hoshin-publish",
                           "on": { "published":      [ { "to": "done" } ],
                                   "publish.failed": [ { "to": "stopped" } ] } },
    "stopped":           { "on": { "build":   [ { "to": "implementing" } ],
                                   "reopen":  [ { "to": "drafting" } ],
                                   "abandon": [ { "to": "abandoned" } ] } },
    "done":              { "terminal": true },
    "rejected":          { "terminal": true },
    "abandoned":         { "terminal": true }
  }
}
```

Notes on the sketch, to settle in the spike (§8):

- The attempt counter. Whether `attempt` is advanced by the judging activity writing entity data, or by the transition itself, depends on what ADR-0018's entity-write path allows an activity to change. The intent: re-entering `implementing` from `judging` on `task.failed` advances it, and entering it from `stopped`, `drafting` or `awaiting-approval` resets it. That reset is the fix for F7.
- `review.high` stops the change; the engineer's `build` event with fix instructions sends it back to `implementing`, which is how `/hoshin:build <instructions>` behaves today.
- `checks.failed` returning to `implementing` assumes the failing check's `onFailure` is `fix`; a check marked `stop` routes to `stopped` through a guard on the payload.

### 5.2 The full track

The same shape with three drafting states (`drafting-intent`, `drafting-spec`, `drafting-plan`), each followed by `validating-*` and `awaiting-accept-*`, then the same build half. `reopen` on any accepted document returns to that document's drafting state, and everything downstream is redone because the transition says so. The `source_*_commit` pins are still written into front matter as a record, but they no longer gate anything; the state does.

Multi-repository changes run the build half per repository. The spike decides between one entity per repository linked to a parent change entity, and one entity whose `judging` activity walks the schedule. Single-repository changes, which every real run so far has been, come first either way.

## 6. Harnesses

### 6.1 Claude Code

The plugin keeps its skills (`skills/*/procedure.md`, unchanged in content) and replaces the hook orchestration with calls to the service:

- **Skill start** (`UserPromptExpansion`): read the change's state; if the skill's event is accepted now, fetch the work (`GET /v1/hoshin/changes/{id}/work`: role, procedure, brief, scope) and inject it; otherwise say why not, from the state.
- **Work finished** (`SubagentStop`, or `Stop` for in-session drafting): post `work.submitted` with a command id derived from the session and work id, so a hook that fires twice applies once.
- **Human decisions** (`/accept`, `/decline`, `/reopen`, `/reject`): post the event. They stay human-only through the harness's `disable-model-invocation` and user-sourced events, as today.

Hooks keep today's contract: always exit 0, errors to stderr, raw UTF-8, injected text under 10,000 characters.

### 6.2 Kata Workbench and the Agent Framework host

Kata moves from the `hoshin` CLI contract (`CLIENTS.md`) to the Shokunin HTTP API and its generated client. The Agent Framework host's loop becomes: fetch work, run a scoped agent, post `work.submitted`, repeat; its scoped tools are unchanged.

### 6.3 The guard

The guard stays, smaller. It no longer owns sessions or parking; it reads the entity's state and the issued work's scope, and refuses writes outside that scope, manual git commits and pushes during a build, and edits to protected configuration. Real integrity remains where it is today, in the judging step, which rejects any attempt where `HEAD` moved outside library-owned commits.

## 7. What changes in each repository

**Moves to Shokunin (ported with its tests):** document readers and schemas, Gherkin validation, `CrossChecker`, plan checks, Red/Green judging and `RedClassifier`, the git and command-runner ports, checks, review recording, publishing. Roughly 12,000 to 14,000 lines of today's product code.

**Retired from Hoshin.Net:** the state machine and gating, `FixState`, the ledger and its paths, `run.json`, `step.json`, Stop counters and parking, the driver, and most of the 20 CLI commands with the black-box contract suites. Roughly 6,000 to 8,000 lines of product code and most of the 8,700 lines of `.mjs` contract tests.

**Stays in a slimmed Hoshin.Net, or moves into the plugin packaging:** the skills, the Claude Code and Antigravity manifests, a thin hook client and the slim guard.

**Changed in Shokunin:** a new module and its definitions; `ArchLayers.txt` gains the module's layers (a law change, reviewed as one); `Shokunin.Host` registers the module's steps.

## 8. Plan

1. **Spike, in Shokunin's test projects.** Write both tracks as definitions and run them against `StatechartRuntime` with the in-memory store and stub activities. Replay REAL-RUN-1's event sequences, including F4's stopped change and F7's mid-build plan correction. Settle the attempt counter (§5.1) and the multi-repository shape (§5.2). No service and no ported code yet.
2. **Module skeleton and the domain port.** Create `Shokunin.Modules.Hoshin` and port the pure document rules and their unit tests. This is mechanical and proves the layer rules accept the module.
3. **Light track end to end, on the durable runtime.** Port the steps the light track needs, publish its definitions, and drive one real light-track change through the API with the plugin's hooks pointed at a local host. This is the slice that replaces REAL-RUN-1's path.
4. **Full track.** Add the drafting, validating and acceptance states for intent, spec and plan.
5. **Clients.** Move Kata Workbench and the Agent Framework host to the API; retire the CLI contract; update `docs/KATA_MIGRATION.md` one last time to point at Shokunin.
6. **Retire Hoshin.Net's engine.** Keep the plugin packaging and skills, or move them into Shokunin's `tools/`.

## 9. Risks

- **Shokunin's own correctness proofs are quarantined.** `docs/system-constraints.md` §4 records that three of the engine's four load-bearing correctness proofs are out of the blocking suite: the per-entity lock (#26), the seq fence against lost updates (#50), and crash recovery without double-applying an activity (#52), plus the deadline bridge (#45). Hoshin would depend on exactly these. A double-applied `judging` activity would commit twice. **Recommendation: #26 and #52 are fixed, and back in the blocking suite, before step 3.** Step 1 does not depend on them.
- **Shokunin has carried no real workload yet.** Its ROADMAP says it is "test-proven, not workload-proven". Hoshin would be the first real consumer; expect the binding model and intake to bend, and budget for Shokunin changes in steps 3 and 4.
- **Running the service on a developer machine.** The host needs Postgres and Keycloak, and today's Hoshin needs nothing but the plugin. The steps also need the product repositories' working trees on the same machine, because they run git and the tests there. Step 3 therefore runs the host locally with Docker; whether a lighter local profile (in-memory store, no Keycloak, bound to loopback) is acceptable is a security decision for Shokunin, not something to slip in.
- **Tenancy is not built.** Slice 5B is next on Shokunin's roadmap. A local, single-engineer host does not need it; a shared team server does.
- **Long-running steps.** A Red/Green judge runs builds and tests that can take minutes. Activities run on workflow-core's executor, so a judge must not run inside the dispatcher's synchronous transition (ADR-0023's off-stack-completion invariant), and its crash recovery must not re-commit (the at-least-once launch gap ADR-0014 records). `JudgeAttemptStep` is made idempotent on its work id and the attempt's start `HEAD`.
- **Two sources of truth.** Documents in git and state in the store can disagree. §3.2's rule (the build log wins) carries over, and the spike includes a disagreement test.

## 10. Decisions needed

1. **Hosting for step 3:** a local Docker host per engineer, or a shared server with the repositories cloned on it.
2. **Quarantine first:** confirm #26 and #52 are fixed before Hoshin runs on the durable runtime.
3. **Multi-repository changes:** in the first release, or after the light and full tracks work for one repository.
4. **`CrossChecker`:** this proposal keeps it as part of plan validation (spec scenarios covered by plan tasks, `depends_on` ordering).
5. **Antigravity:** keep it as a second thin harness, or drop it.
6. **Where the decision is recorded:** this proposal becomes a Shokunin ADR; Hoshin.Net's `DESIGN.md` and `AGENTS.md` are updated when step 6 lands, not before.
