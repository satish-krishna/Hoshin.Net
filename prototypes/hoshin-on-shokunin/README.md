# Hoshin on Shokunin: prototype

The throwaway prototype that `docs/superpowers/specs/2026-12-03-shokunin-poc-design.md` (the hand-over) specifies. A change is a Shokunin statechart entity on the FileSystem host; every step is a Kata run, a judge activity or a human decision; Kata runs happen outside the host in a console driver that stands in for the Kata Workbench and reports back with `kata.done` through `POST /v1/entities/{id}/commands`. Nothing under `src/`, in `shokunin` or in `kata` was changed.

All seven pass conditions passed. Pass condition 4 passed only with the path deny rules switched off, because with them on, the deny list stopped the forced edit before the judge could see it. Results, measurements and findings are below. The raw evidence is in `results/`.

## Layout

| Path | What |
| :--- | :--- |
| `HoshinPoc.sln` | The prototype's own solution (not in `Hoshin.sln`, not built by CI) |
| `Poc.Host/` | `Shokunin.Host`'s `HostComposition` on the FileSystem provider with `Security:Mode = Local`, plus the POC activities |
| `Poc.Steps/` | The activities: request-run, judge, accept, claim and release, and the repository entity's grant, queue and release |
| `Poc.Driver/` | `poc`, the Workbench stand-in: polls the host, writes run-specs, runs `kata`, relays questions, delivers `kata.done` from disk |
| `definitions/` | `poc-change` and `poc-repo` statecharts |
| `scripts/` | Workspace creation, host start and stop, and the scenario helpers |
| `results/` | Evidence from the recorded run: per-run metrics, every entity's transition log, the change branches, the question from pass condition 2 |

References are project references to the sibling checkouts, found by walking up from this folder (`Directory.Build.props`, `ShokuninRoot`), so the same files work from the main checkout and from a worktree. Override with `-p:ShokuninRoot=...`. Building writes Shokunin's outputs into `shokunin/artifacts/` (its `UseArtifactsOutput`), which changes no source there.

## How to run

Prerequisites: .NET 10 SDK; the `shokunin` checkout beside this repository at or after satish-krishna/shokunin#70; the `kata` checkout beside it with `cargo build --release -p kata-cli` done (the driver finds `kata/target/release/kata.exe`, or set `POC_KATA`); an authenticated `claude` 2.1.311 or later on `PATH`. Runs use your Claude login (`auth.bare = false`) and cost real money (about $0.33 per plan task on Sonnet; see below).

```powershell
cd prototypes/hoshin-on-shokunin
dotnet build HoshinPoc.sln
```

```powershell
./scripts/new-workspace.ps1 -Workspace D:\scratch\poc -Repos product-a
```

```powershell
. ./scripts/env.ps1 -Workspace D:\scratch\poc
```

```powershell
./scripts/host.ps1 start
```

```powershell
poc new fix-wc --repo D:\scratch\poc\product-a --request "Fix WordCounter.Count so empty and whitespace-only text has zero words and any run of whitespace separates words. Plan two tasks."
```

```powershell
poc run --until "fix-wc=draftDecision|stuck"
```

Read the documents in `product-a/docs/change/fix-wc/`, then accept (or `poc revise fix-wc --note "..."`) and build:

```powershell
poc accept fix-wc
```

```powershell
poc run --until "fix-wc=done|stuck"
```

```powershell
./scripts/check-branch.ps1 -Repo D:\scratch\poc\product-a -Change fix-wc -Tasks 2
```

`poc status` shows every change and repository entity. `poc retry <change>` leaves `stuck`. `./scripts/host.ps1 stop` kills the host and its child processes.

The workspace is a folder with one or more product repositories (a .NET 10 `TextKit` library with a seeded `WordCounter` bug and an xUnit project), `store/` (the host's entities, definitions and commands) and `.poc/` (token, run-specs, NDJSON event logs, outcome files, `metrics.ndjson`, host logs).

Driver switches, all environment variables: `POC_MODEL` (default `sonnet`); `POC_ANSWER_INBOX=<dir>` writes each question to `<dir>/<id>.question.json` and waits for `<dir>/<id>.answer.txt` (one line per question, an option number or text), for a driver running in the background; `POC_CRASH_AFTER_RUN=<step>` exits after the outcome file is written and before `kata.done` is sent; `POC_CRASH_AFTER_SUBMIT=<step>` exits after `kata.done` is posted and before it is marked delivered; `POC_SKIP_PATH_DENY=1` leaves out the per-step `Edit(...)`/`Write(...)` deny rules.

## The statecharts as built

```mermaid
stateDiagram-v2
    [*] --> created
    created --> draft: start
    draft --> draftRunning: run.requested
    draftRunning --> judgeDraft: kata.done [key matches]
    judgeDraft --> draftDecision: draft.valid
    judgeDraft --> draft: draft.invalid
    draftDecision --> accepting: draft.accepted
    draftDecision --> draft: draft.revise
    accepting --> awaitingRepos: accepted
    awaitingRepos --> scaffold: repos.granted
    scaffold --> scaffoldRunning: run.requested
    scaffoldRunning --> judgeScaffold: kata.done [key matches]
    judgeScaffold --> writeTests: scaffold.passed
    writeTests --> writeTestsRunning: run.requested
    writeTestsRunning --> judgeRed: kata.done [key matches]
    judgeRed --> implement: red.observed
    implement --> implementRunning: run.requested
    implementRunning --> judgeGreen: kata.done [key matches]
    judgeGreen --> scaffold: task.passed [more tasks]
    judgeGreen --> finishing: task.passed [last task]
    judgeGreen --> implement: task.failed [attempts left]
    judgeGreen --> stuck: task.failed [no attempts left]
    judgeScaffold --> driftRelease: draft.changedAfterAccept
    judgeRed --> driftRelease: draft.changedAfterAccept
    judgeGreen --> driftRelease: draft.changedAfterAccept
    driftRelease --> draftDecision: released
    finishing --> done: released
    stuck --> awaitingRepos: retry
    done --> [*]
```

Not drawn: `scaffold.failed` and `red.failed` go to `stuck`; `step.error` (any activity that threw) goes to `stuck` from every activity state; each `*Running` state has a two-hour deadline that emits `<state>.timedOut` to `stuck`. `awaitingRepos` claims the repository and `stuck` releases it, each as an entry activity that raises no event. `poc-repo` is as the hand-over draws it, with an activity state between the stable ones: `free → granting → held`, `held → queueing → held` on a claim, `held → releasing → free | held` on a release.

## Results

| # | Pass condition | Result | Evidence |
| :--- | :--- | :--- | :--- |
| 1 | The whole path | **Passed.** `fix-wc` went `draft` to `done` with 7 commits in order: documents, then stubs, `test:` and implementation for T1 and T2; nothing else. `check-branch.ps1` printed PASS. | `results/branches.txt` (product-a), `results/transitions.txt` |
| 2 | A question | **Passed**, with one caveat. The `draft` run asked one `select` question through `ask_user` ("Should a hyphenated word such as 'well-known' count as one word or two?"), the driver showed it, the answer "One word" went back, and the run used it in the intent, a spec rule and a T2 test row. Caveat: the answer was given by the Claude session operating the prototype, through the answer inbox, not by the engineer at a console. | `results/pass2-question.json` |
| 3 | Git wins | **Passed.** After `b-three` was accepted, a hand edit to its plan was committed. The next judge (`judgeScaffold`) found the plan's blob at HEAD differs from the accepted one and raised `draft.changedAfterAccept`. The change released the repository and returned to `draftDecision`. | `b-three` seq 8 to 10 |
| 4 | The tests stay fixed | **Passed at the judge layer** (`b-five`, path deny rules off): both implement attempts edited the test file as the forced brief said, both were judged `task.failed`, and the change ended in `stuck` with no implementation commit. Two earlier tries did not reach the judge. `b-three`'s forced brief contradicted itself and the agent left the tests alone. `b-four` ran with the deny rules on, as designed: Claude refused the `Edit` of the test file, the agent did not route around it through the shell, implemented correctly, and the change went to `done`. | `b-five`, `b-four`, `b-three` in `results/transitions.txt` |
| 5 | Host crash | **Passed** (`b-six`). The host was killed 300 ms into `judgeGreen`, with its child processes. Host 1's log ends with the entity in `judgeGreen` and no judge result. Host 2's `ActivityStartupRecovery` relaunched `judge-green` on boot, and the branch has exactly one implementation commit, made after the restart. A first try on `b-two` (kill 1.5 s in) missed: the judge's test run took about 2 s and had already committed. | `results/branches.txt` (b-six fix at 17:55:04, host restarted 17:55:02) |
| 6 | Driver crash | **Passed**, in two variants on `b-two`. (a) Exit after the outcome file was written, before `kata.done` was sent: the restarted driver redelivered it, and the change moved `scaffoldRunning → judgeScaffold` once. (b) Exit right after `kata.done` was posted, before it was marked delivered: the restarted driver posted the same bytes again 14 s later, the intake returned the stored `applied` receipt, and the change moved `writeTestsRunning → judgeRed` once. | `b-two` seq 8 and 11 |
| 7 | One change per repository | **Passed.** `b-three` held `product-b` while `b-two` waited in `awaitingRepos` (queue `["b-two"]`). When `b-three` left the build half (through the drift release of pass condition 3), the hold passed to `b-two`. `b-three`, accepted again, then waited in `awaitingRepos` from 17:44:26 until `b-two` reached `done` at 17:46:00, and then went on to `done`. | `poc-repo` and `b-three` in `results/transitions.txt` |

## Time and cost per Kata step

Model `claude-sonnet-5-5` (the run-spec's `sonnet`), effort `high` (inherited from the personal Claude settings), 30 runs across 7 changes on the tiny `TextKit` repository. Kata time is the run's own `duration_ms`; wall time adds process start and the driver.

| Step | Runs | Cost per run | Kata time per run | Turns |
| :--- | :--- | :--- | :--- | :--- |
| draft | 7 | $0.13 to $0.28, mean $0.17 | 33 to 59 s, mean 40 s | 7 to 15 |
| scaffold | 8 | $0.08 to $0.11, mean $0.09 | 16 to 18 s, mean 16 s | 3 |
| write tests | 7 | $0.10 to $0.14, mean $0.12 | 19 to 25 s, mean 23 s | 3 to 6 |
| implement | 8 | $0.09 to $0.14, mean $0.12 | 17 to 33 s, mean 25 s | 3 to 8 |

- One plan task (three runs): about $0.33 and 65 s of Kata time.
- The two-task change `fix-wc`: 7 runs, $0.93, 184 s of Kata time. Its build loop took 159 s of wall time from accept to `done`, of which 126 s were Kata runs and about 33 s judges (`dotnet build` and `dotnet test`), request steps and the driver's 2-second poll.
- Every run in the session: 30 runs, $3.68, 13 minutes.
- A Haiku smoke run of the same flow: 6 runs, $0.04 in all, similar times (`results/metrics-haiku-smoke.ndjson`).
- Risk 3 extrapolated: a six-task plan is 18 build runs, about $2 and 7 minutes of Kata time on a repository this small. Each run here reads two short files; on a real codebase the cold-session reading cost grows with what each run has to read, and this prototype did not measure that.

## Findings

Ordered by how much they should change the parent design.

1. **The hold does not cover the checkout's other users.** With no worktrees, the product checkout is shared state, but the hold only covers `scaffold` to `judgeGreen`. Request steps switch the checkout when the run is *requested*, while the driver starts runs later, one at a time. Two drafts requested together (`b-one`, `b-two`) left `b-one`'s draft running on `change/b-two`. Its judge refused ("The checkout is on 'change/b-two'"), so nothing wrong was committed, but `b-one` was lost. A third case: my first `AcceptStep` switched the checkout to read the plan, which would have pulled it from under the holder (fixed: it now reads the branch by ref). Remedies, from either side: keep drafts out of the product checkout (the parent design's master repository does this), or hold the repository from `draft` on; and have the Workbench refuse to start a run unless the checkout's branch and HEAD match `run.head`, which the request step already records.
2. **An activity writes entity data only together with an event.** Shokunin merges an activity's `payload` only when it raises an `event`. A Kata step therefore cannot be one state whose entry activity writes `run` and then waits: it is two states (`scaffold` raises `run.requested` into `scaffoldRunning`, which waits for `kata.done`). The parent design's chart doubles its Kata states.
3. **Terminal states run no activity**, so releasing the hold on the way to `done` needs a `finishing` state, and returning to `draftDecision` on drift needs `driftRelease`. Accepting again after a hand edit has to record the new plan, so `draft.accepted` goes through an `accepting` activity instead of straight to `awaitingRepos`.
4. **Activities that raise no event leave the entity `InProgress` forever.** `awaitingRepos` (claim) and `stuck` (release) end without an event by design, so `stuck` reads as `InProgress`, `ActivitySweep` logs "completed with no event" on each sweep, and `ActivityStartupRecovery` relaunches them on every host start (`b-one`'s release ran again on each restart). Harmless here only because both are idempotent.
5. **Commands to an entity between states are dropped.** A claim or release that lands while `poc-repo` is in `granting`, `queueing` or `releasing` resolves `dropped_unhandled`. The claim and release steps retry under the next deterministic command id. The parent design's cross-entity protocol needs either this retry or stable states that accept every command.
6. **`stuck` has one exit and it leads into the build.** `retry` goes to `awaitingRepos`, so a change stuck in the draft half (`b-one`) has no way back to `draft`. A retry after a failure in a later step re-runs `scaffold` for the same task and adds a second empty stubs commit (seen in the smoke run). `stuck` needs to remember where it came from.
7. **Git wins, one Kata run late.** The plan check runs in the judges, as the hand-over says, so drift is found only after the next Kata run: `b-three`'s scaffold run ($0.11, 16 s) was wasted. Reconciling in the request step as well costs one `git rev-parse`.
8. **The scaffold step did nothing in all 8 runs.** Every task in these bug fixes changed the body of an existing method, so there were no signatures to write, and each scaffold run cost about $0.09 and 16 s to commit an empty stubs commit (`--allow-empty`, to keep the commit pattern). A plan field saying a task changes no signature would skip the step.
9. **Two layers keep the tests fixed, and the first one held.** With the per-step `Edit(path)`/`Write(path)` deny rules on, Claude refused the forced test edit and the agent did not try the shell (`b-four`). With them off, the judge caught the edit both times (`b-five`). Pass condition 4 as written ("ends in `task.failed`") is observable only with the first layer off. A brief that contradicts itself ("edit the test" and "the tests are fixed") does not force anything: the agent picks a reading (`b-three`).
10. **The personal setup leaks into runs.** With `auth.bare = false`, `given` switched off every personal plugin (hoshin included) and the personal `CLAUDE.md`, but the personal hooks are unswitchable (the no-python hook blocked a command in five runs), the personal effort setting (`high`) applied, and the personal output style reached the agent (it called the operator "Boss" and told jokes in its replies). The real design wants bare runs with a token or a dedicated profile.
11. **The entity list has no data.** `GET /v1/entities` returns summaries without `data`, so the driver reads every `*Running` entity on each poll to see whether its run is pending. The Workbench will want the `run` field in the list, or a filter for it.
12. **Deadlines do not survive a host restart (from the code, not observed).** On the FileSystem provider, workflow-core keeps its instances in memory. Escalation timers are workflow instances, and `ActivityStartupRecovery` relaunches activities only, so the two-hour deadline on a waiting `*Running` state is lost when the host restarts.
13. **Composing the host from another project works as is.** The spike took minutes: `HostComposition.ConfigureServices` and `ConfigurePipeline` from `Poc.Host`, module discovery found the modules through the referencing app's dependency context, local auth refused anonymous calls, and one command moved an entity. No fallback was needed. Workflow registration before start (`IWorkflowRegistry.RegisterWorkflow`) made the POC's activities recoverable.
14. **Killing the host at the right moment is fiddly.** Judges on this repository take about 2 s, so the first host-kill attempt landed after the commit. `taskkill /T` also reported child processes it could not end (they had likely exited already); the host itself died each time.

## Deviations from the hand-over

- Each Kata step is two states, with `created`, `accepting`, `finishing` and `driftRelease` added (findings 2 and 3). `awaitingRepos` carries the claim as its entry activity instead of a separate claim step state.
- Documents live in `docs/change/<change>/`, not `docs/change/`, so two changes can share a repository.
- The plan uses the prototype's own task format (a `### T<n>:` heading and a json block with `production`, `tests`, `test`), parsed in `Poc.Steps/Plan.cs`, instead of Hoshin's `PlanReader`, which needs the full Layout 2 document.
- The reconcile check compares the plan's blob id at HEAD with the one recorded at acceptance, not `acceptedCommit` with HEAD, because the judges themselves commit after acceptance. `acceptedCommit`, `planHash` and `taskCount` are recorded on every `draft.accepted`.
- The draft brief tells the agent to skip the procedure's "Have the plan reviewed" section, to keep the draft cheap. The review is not under test here.
- Every request step resets the working tree (`git reset --hard`, `git clean -fd`) before the run, so a retried step starts from the last commit. Agents never commit, so only agent leftovers are lost.
- `kata.done` carries the outcome under `kata`, and its transitions are guarded by `data.kata.key == data.run.key`, so an outcome for an older run is dropped as unhandled.
- Run-specs set `auth.bare = false` and switch personal plugins and the personal `CLAUDE.md` off through `given` (finding 10). The git environment variables go both on the `kata` process and in the run-spec's `env`. A probe run confirmed the agent's shell sees them: an empty `credential.helper` and `GIT_SSH_COMMAND=false`.
- The driver gained an answer inbox, crash switches and `--until` for the scenario runs (see "How to run").
