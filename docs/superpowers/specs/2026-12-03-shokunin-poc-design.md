# Hoshin on Shokunin: prototype (design)

Status: ready to build. This is the hand-over document for the prototype that "First step" in `2026-12-02-shokunin-statechart-design.md` (the parent design) calls for. Read the parent's "Design" section for the why; this document says what to build, where, and how to know it worked. Where the two differ, this document wins for the prototype only.

## Goal

Prove the orchestration shape of the parent design on one real small fix, without touching any existing code:

- a change is a Shokunin statechart entity on the FileSystem host, and every step is a Kata run, a judge step or a human decision;
- a Kata run happens outside the host, and its completion comes back as `kata.done` through `POST /v1/entities/{id}/commands`;
- the build loop is a cycle of entity states over `taskIndex`, with tests written before the implementation and judged Red, then Green;
- git wins over the entity, a crash on either side recovers, and only one change builds in a product repository at a time.

The prototype does not prove Hoshin's capability (document formats, verdict policies, checks, baselines, publishing). Those already work in Hoshin today and are ported later.

## Constraints

- **No changes to existing code.** Not to `src/` in this repository, not to the `kata` repository (Workbench, `kata-sdlc`, `Kata.Workflows`), not to the `shokunin` repository. The prototype references them as they are.
- **No git worktrees.** Every run and every judge works in the product repository's own checkout (parent design, "Decisions").
- **Throwaway by default.** Code is written to answer the pass conditions, not to be ported. Duplicating a rule the real design gives one owner (for example a deny list) is accepted here and noted where it happens.
- **US English, one line per paragraph, Mermaid for diagrams** (`CONTRIBUTING.md`).

## Where it lives

A new folder in this repository, outside `src/`, with its own solution:

| Path under `prototypes/hoshin-on-shokunin/` | What |
| :--- | :--- |
| `HoshinPoc.sln` | The prototype's own solution |
| `Poc.Host/` | ASP.NET host: Shokunin's host composition on the FileSystem provider plus the POC steps |
| `Poc.Steps/` | Judge steps and their activity workflows |
| `Poc.Driver/` | Console app standing in for the Workbench |
| `definitions/` | Statechart and workflow definitions (JSON) |
| `scripts/` | Creates the scratch workspace and runs the scenarios |
| `README.md` | How to run it, and the findings |

Why here: CI's change filter (`.github/workflows/ci.yml`, `src_changed`) only builds and tests when a path under `src/` changes, and `Hoshin.sln` does not list this folder, so nothing the prototype does can break or slow existing tests. It is not built in CI at all; it runs on the engineer's machine.

References, all as project references to the sibling checkouts, no packages published:

| From | To | Why |
| :--- | :--- | :--- |
| `Poc.Host` | `../../../shokunin/service/src/Shokunin.Host/Shokunin.Host.csproj` | `HostComposition.ConfigureServices` and `ConfigurePipeline` are public; the host is composed, not copied |
| `Poc.Steps` | `../../src/Hoshin.Workflow/Hoshin.Workflow.csproj` (optional) | Only for reading documents (the plan's tasks and test commands) if its readers can be used standalone; otherwise parse the plan in the prototype |
| `Poc.Driver` | none | Talks HTTP to the host and runs the `kata` binary |

## Components

```mermaid
flowchart LR
    subgraph Host["Poc.Host (loopback, Security:Mode = Local)"]
        E[(FileSystem store:<br/>entities, definitions, commands)]
        J[Judge steps<br/>Poc.Steps]
    end
    D[Poc.Driver<br/>Workbench stand-in] -->|GET /v1/entities| Host
    D -->|POST /v1/entities/id/commands| Host
    D -->|kata run spec.json| K[kata binary]
    K -->|NDJSON events on stdout| D
    D -->|answer / decide on stdin| K
    K -->|edits| R[(scratch product repo)]
    J -->|git, build, tests| R
```

### Poc.Host

Follow `Program.cs` in `Shokunin.Host`, with the FileSystem selection that `FileSystemAppFactory` (`service/tests/Shokunin.IntegrationTests/FileSystemAppFactory.cs`) uses: `PersistenceProvider.FileSystem`, a root folder under the scratch workspace, `Security:Mode = "Local"`, `Security:LocalToken` from an environment variable the driver sets, bound to `127.0.0.1`. `WorkflowsModule` registers an empty `IStepTypeRegistry`; register the POC's own registry after `ConfigureServices` so it wins, the way `Kata.Workflows`' README shows. Register the POC's activity workflows the way `FileSystemHostTests` does (`IWorkflowRegistry.RegisterWorkflow` before start).

### Poc.Driver

A console app with three commands:

- `poc new <change> --repo <path>`: publishes the definitions if missing, creates the change entity (lowercase id) and the repository entity if missing.
- `poc accept <change>` and `poc revise <change>`: submit the decision event as a command.
- `poc run`: the loop below, until stopped.

The loop:

1. Poll `GET /v1/entities` every two seconds for change entities whose `run` field holds a request with no outcome yet.
2. Write a run-spec JSON for the request (see "Run-specs") and start `kata run <spec>` with stdin and stdout redirected.
3. Print each NDJSON event in a readable line. On `ask.requested`, print the questions, read the answer from the console, and write `answer <id> <json>` to Kata's stdin. On `permission.requested`, ask allow or deny and write `decide <id> allow|deny`.
4. When the run ends, write the outcome (exit code, `run.diff`, result) to `<workspace>/.poc/outcomes/<correlation key>.json`, then submit `kata.done` with `commandId` = correlation key and the outcome as payload. Poll `GET /v1/commands/{id}` until `applied`, `dropped_stale` or `dropped_unhandled`, then move the file to `delivered/`.
5. On start, before polling, resubmit every outcome file not yet in `delivered/`, byte for byte as first sent.

Only one run at a time; that is enough for the prototype.

### Run-specs

One run-spec per Kata step, written by the driver. This duplicates what `kata-sdlc/src/permissions.rs` will own in the real design; accepted for the prototype.

- `task`: the brief. It names the procedure file to follow by absolute path (for example `D:/workspaces/Hoshin.Net/skills/fix/procedure.md`) and gives the change, the task and the files. The hoshin plugin is **not** loaded, so none of Hoshin's hooks or guard run inside the prototype.
- `permissions`: `mode = "auto"`, a `deny` list per step kind: always `Bash(git push*)`, `Bash(git -C* push*)`, `Bash(gh *)`, `Bash(git remote*)`, `Bash(git commit*)`, `Bash(* --no-verify*)`, `Bash(git config*)`; for `write-tests`, also deny writing production paths named in the plan; for `implement`, also deny writing the task's test files.
- Environment: the driver starts `kata` with `GIT_CONFIG_COUNT=1`, `GIT_CONFIG_KEY_0=credential.helper`, `GIT_CONFIG_VALUE_0=` (an empty credential helper) and `GIT_SSH_COMMAND=false`, so a push fails however it is spelled. Check with `kata validate` and one run that the agent's shell inherits them; if it does not, find the run-spec's way to set environment variables in `kata/docs/consuming-kata.md`.
- `interactive`: enabled for `draft` only. For the build steps, the brief says not to ask, and the driver answers any question with "decide yourself and record it" so the run continues.

Agents never commit; judge steps commit. That keeps the commit history under the host's control and makes "no duplicate commits" checkable.

## The statecharts

### `poc-change` (the light track, cut down)

```mermaid
stateDiagram-v2
    [*] --> draft
    draft --> judgeDraft: kata.done
    judgeDraft --> draftDecision: draft.valid
    judgeDraft --> draft: draft.invalid
    draftDecision --> awaitingRepos: draft.accepted
    draftDecision --> draft: draft.revise
    awaitingRepos --> scaffold: repos.granted
    scaffold --> judgeScaffold: kata.done
    judgeScaffold --> writeTests: scaffold.passed
    judgeScaffold --> stuck: scaffold.failed
    writeTests --> judgeRed: kata.done
    judgeRed --> implement: red.observed
    judgeRed --> stuck: red.failed
    implement --> judgeGreen: kata.done
    judgeGreen --> scaffold: task.passed [more tasks]
    judgeGreen --> done: task.passed [last task]
    judgeGreen --> implement: task.failed [attempts left]
    judgeGreen --> stuck: task.failed [no attempts left]
    stuck --> awaitingRepos: retry
    judgeScaffold --> draftDecision: draft.changedAfterAccept
    judgeRed --> draftDecision: draft.changedAfterAccept
    judgeGreen --> draftDecision: draft.changedAfterAccept
    done --> [*]
```

Left out on purpose: review, fix, checks, baselines and publishing. Each is one more Kata step plus one judge, the same pattern the build loop proves. `done` commits nothing new and pushes nothing.

Holding the repository: from `scaffold` until `done`, `stuck` or a return to `draftDecision`; each of those states releases on entry. `stuck` releases so another change can go ahead.

Entity data (declare it in the definition's `dataSchema`, ADR-0020): `repo`, `branch`, `base`, `acceptedCommit`, `taskIndex`, `taskCount`, `attempt`, `maxAttempts` (3), `run` (correlation key, step, brief, interactive flag, outcome-received flag).

### `poc-repo`

```mermaid
stateDiagram-v2
    [*] --> free
    free --> held: claim / holder = change
    held --> held: claim from another change / append to queue
    held --> free: release [queue empty]
    held --> held: release [queue not empty] / holder = next, grant next
```

Id: the product repository's normalized path, lowercase, with separators replaced. Data: `holder`, `queue`. The holder check on claim (parent design, "Leaked holds") is in scope.

## Steps

Kata step states (`draft`, `scaffold`, `writeTests`, `implement`) have an entry activity, `RequestRunStep`, that writes the `run` field with a new lowercase correlation key (`<change>-<state>-<taskIndex>-<attempt>-<entry seq>`). The state then waits for `kata.done`. Give each a deadline (ADR-0019) of two hours that emits `<state>.timedOut`, routed to `stuck`.

Judge steps (activities, idempotent on correlation key plus `HEAD` at the request):

| Step | Checks | Commits | Emits |
| :--- | :--- | :--- | :--- |
| `JudgeDraftStep` | The three documents exist and the plan parses into tasks, each with production files, test files and a test command | The documents, as one commit | `draft.valid`, `draft.invalid`; on `draft.valid` writes `taskCount` and `acceptedCommit` |
| `ClaimReposStep` / `ReleaseReposStep` | Submits `claim` or `release` to the repository entity in process (`CommandSubmitter` is public and registered by the Entities module) with a deterministic `commandId` | Nothing | Nothing; the repository entity submits `repos.granted` to the change |
| `ReconcileStep` (first thing every judge below does) | The plan at `HEAD` matches `acceptedCommit` | Nothing | `draft.changedAfterAccept` on drift |
| `JudgeScaffoldStep` | The diff touches only the task's production files; the build command succeeds | The stubs | `scaffold.passed`, `scaffold.failed` |
| `JudgeRedStep` | The diff touches only the task's test files; the build succeeds; the task's test command fails | The tests (`test:` commit) | `red.observed`, `red.failed` |
| `JudgeGreenStep` | The diff touches none of the task's test files; the task's test command passes | The implementation | `task.passed` (writes `taskIndex + 1`, resets `attempt`), `task.failed` (writes `attempt + 1`) |

"Every new member body only throws" is not checked: if the scaffold step implements real logic, `JudgeRedStep` sees the tests pass and fails the step, which is enough for the prototype.

## The scratch workspace

`scripts/new-workspace.ps1` creates, under a folder the engineer names:

- a product repository: a small .NET 10 class library and an xUnit test project, with one seeded bug that a two-task fix covers, committed on `main`;
- the change branch, created by the driver's `poc new`;
- the host's store folder and the driver's `.poc/` folder.

The documents (intent, spec, plan) go in the product repository under `docs/change/` for the prototype. The ai-sdlc master repository layout is not needed to prove the shape.

## Pass conditions

Run each as a scenario script under `scripts/` where it can be automated; the interactive one is run by hand.

1. **The whole path.** A new change on the scratch repository goes from `draft` to `done`. The branch then holds, in order: the documents commit, and for each task a stubs commit, a `test:` commit and an implementation commit. No other commits.
2. **A question.** The `draft` run asks one question through `ask_user`; the driver shows it, the engineer answers, and the run uses the answer.
3. **Git wins.** After `draft.accepted`, editing the plan by hand and committing sends the change back to `draftDecision` at the next judge.
4. **The tests stay fixed.** An `implement` brief that tells the agent to change a test file (forced for this scenario) ends in `task.failed`, not `task.passed`.
5. **Host crash.** Killing `Poc.Host` while `JudgeGreenStep` runs and starting it again relaunches the judge, and the branch has exactly one implementation commit for that task.
6. **Driver crash.** Killing `Poc.Driver` after a Kata run ends and before its `kata.done` is applied, then starting it again, delivers the outcome once and the change moves on once.
7. **One change per repository.** A second change on the same repository waits in `awaitingRepos` until the first reaches `done` or `stuck`, then proceeds.

If one fails, write down why in the README's "Findings" section before changing anything; a failure is the useful result of a prototype.

## Order of work

1. **Spike, half a day at most:** `Poc.Host` starts on the FileSystem provider with local auth and a one-state definition, and a command submitted with `curl` moves an entity. If composing `Shokunin.Host` from another project fails, stop and report; the fallback is a copy of its `Program.cs` wiring in `Poc.Host`.
2. Definitions and `RequestRunStep`; `Poc.Driver` runs `draft` end to end with a stub brief. Pass condition 2.
3. `JudgeDraftStep`, the decision commands, `ReconcileStep`. Pass condition 3.
4. The build loop and its three judges. Pass conditions 1 and 4.
5. `poc-repo`, claim and release. Pass condition 7.
6. The crash scenarios. Pass conditions 5 and 6.
7. README with how to run it and the findings, including measured time and cost per Kata step (parent design, risk 3).

## Out of scope

- The Kata Workbench, `kata-sdlc` and `Kata.Workflows`: no change; the driver stands in for the Workbench.
- Hoshin's `src/`: no change; nothing is ported.
- The full track, review, fix, checks, baselines, publishing, pull requests, multi-repository changes, the ai-sdlc master repository layout, `hoshin check`, and the skill procedure changes from the parent design's "Skills" section (briefs carry the extra instructions instead).

## What to hand back

The branch with `prototypes/hoshin-on-shokunin/`, the README's findings, and for each pass condition: passed, failed with why, or not reached. The parent design is revised from those findings before any port starts.
