# Real run 1: findings

The first real change run through the installed Hoshin.Net plugin (`hoshin@hoshin-net` 2.0.0, built from `main` at `69dac99`), started 2026-11-28. This is TASKS.md's "Remaining work" item 1. The engineer runs it from a Claude Code session started in `D:\Repos\shokunin`, as a light-track fix for an intermittent test (issue #45 first).

Rules for the run: nothing in Hoshin.Net changes while it runs, the session stays open from start to finish, and the installed plugin is not reinstalled. For a local folder marketplace Claude Code runs the hooks from the source folder, `artifacts/claude-code` (`${CLAUDE_PLUGIN_ROOT}`; `claude plugin list` says "Read from" it), not from the copy it keeps in `~/.claude/plugins/cache/hoshin-net/hoshin/2.0.0`. Every surprise is logged here with the step it happened at; the gaps are addressed after the run, each with a failing test first.

## Index

| ID | Step | Finding | Severity | Tracks to | Status |
| :--- | :--- | :--- | :--- | :--- | :--- |
| F1 | setup | `/hoshin:setup` is a stub: no hook step, no procedure, no command that writes `.hoshin.json` | blocks a new repository | B09 (D9 (a)) | open, worked around |
| F2 | any | A closed or crashed session locks its change for 24 hours | blocks after a crash | R-new-2 (not in TASKS.md yet) | known before the run, not hit |
| F3 | build, T1 | The guard refuses every edit in a change's copy, because the copy's path contains `\.hoshin\` | blocks every build in a copy | new; R16 is the guard's task | fixed in source; both installs went to the wrong folder; now in `artifacts/claude-code/lib`, unconfirmed; T1 exhausted |
| F4 | build, T1 | Three refusals by the guard exhausted T1, and the run stopped with no way to reset the task | ends a change over a tool bug | new | stopped is its own state, and `retry <task>` restarts the task (PR 1 of (c)); abandon with commits still open |
| F5 | build, T1 | The Red rule refused a write to the session's scratchpad, outside every repository | blocks preparing work outside the repo | new; R16 | open, reported by the session |
| F6 | plan → build, T1 | The plan check accepted a test-only task with no `test` command, so hoshin treated it as a no-test task and refused every edit to the test it exists to change | blocks any change that fixes a test | D5 (only half built); B10; D13; R19 | test-only tasks built during the run; `reopen` packaged; plan check built (PR 2): a no-test task that lists a test path is refused at drafting |
| F7 | build, T1 after reopen | Reopening and re-accepting the plan mid-build moved HEAD with hoshin's own document commits; the head guard called that "HEAD moved outside the workflow" and burned T1's last attempt | ends a change whenever a plan is corrected mid-build | new; found because `reopen` was packaged in F6 | fixed (PR 1 of (c)): accepting the plan again restarts every unfinished task from the new HEAD |
| F8 | plan → build | In the single-repo layout, a task's test command runs at the repository root, while the ledger and GRAMMAR say the app's folder | wrong-path plans fail at Green | new | fixed: paths are from the root; the plan check refuses a path or test argument that isn't on the base |

## F1 · `/hoshin:setup` can't set up a repository

- **Step:** the first command of the run, `/hoshin:setup` in shokunin, which had no `.hoshin.json`.
- **What happened:** the session started reading hoshin's own source code to work out what to write.
- **Expected:** setup proposes the system and its apps, the engineer confirms, and the library writes and commits `.hoshin.json` (and the instructions block), as the original does.
- **Cause:**
  - The installed `skills/setup/references/procedure.md` is 13 lines of goals and names no file, field or command. The original's setup skill and its references are about 130 lines (`SKILL.md`, `new-master.md`, `single-repo.md`, `hooks.md`, `naming.md`).
  - `hook start` returns nothing for setup (`src/Hoshin.Cli/Hooks/StartHandler.cs:36`), so no brief reaches the model.
  - The CLI has no command that creates the marker; `instructions --write` writes only the CLAUDE.md block.
  - D9 was answered (a) on 2026-11-26 (setup gets a hook-issued step, and the library writes and commits what the engineer settled), but B09 was never built.
- **Also wrong:** TASKS.md's "Remaining work" says "None of this blocks using Hoshin.Net from Claude Code" and files B09 under EPIC-B. Setup is the first step for any repository not already set up, so it blocks. N07's install test started from a workspace that already had a marker, which is why it didn't catch this.
- **Workaround used:** the session was told to stop reading code and write `.hoshin.json` by hand from `docs/GRAMMAR.md` ("The marker, `.hoshin.json`"): single-repo layout, one system `shokunin`, one app `shokunin` at `.`. The engineer commits it on shokunin's `main`, since the marker and app folders are read from the base branch.
- **To address:** build B09 as TASKS.md describes, at least the new-master and single-repo modes; a hook test that `/hoshin:setup` in a repository with no marker gets a brief, and that what the engineer settles is written and committed by the library. Correct the "Remaining work" claim. Expect the same gap in `/hoshin:context` (B08, same shape).

## F2 · A closed or crashed session locks its change for 24 hours

- **Step:** any step, when the session that owns the run ends without finishing it.
- **What happens:** the next session's command is refused with "Another session (…) currently owns the active … run for this change. Wait for that session to finish", for 24 hours (`HookSessionScope.StaleStepWindow`, `src/Hoshin.Cli/Hooks/HookSessionScope.cs:11`). `packaging/claude-code/hooks/hooks.json` registers no SessionEnd, so nothing releases the run.
- **Known from:** the reviewer's round-3 fixture audit; the original's `fix-finishes-an-uncommitted-draft` (Fix16) fails on it. It came to `main` with R23 as N02, without the gate that caught it.
- **Engineer's decision (2026-11-27):** ownership ends when the owning session ends (SessionEnd → `hoshin hook end`), and a crashed session's run is taken over by retyping the command with `--take-over`, which the refusal names. Two live sessions stay blocked (R21 (10)).
- **Gate:** written against round 3's parity harness, on the local branch `wip/r-new-2-gate` (`dabfbb0`, unpushed): `RunOwnershipAcceptanceTests.cs`, `Session.End()`, and Fix16's take-over step. `main` has no parity harness, so the gate needs porting to round 2's.
- **Run status:** not hit; the session is kept open to avoid it.

## F3 · The guard refuses every edit in a change's copy

- **Step:** `/hoshin:build`, T1's implementer, at its first test edit.
- **What happened:** the implementer drafted its test edits and the guard refused both writes ("The change's documents in .hoshin/, .agents/, .claude-plugin/, and .git/ are not edited during a build."). Nothing changed in the working tree and no test ran. The implementer stopped rather than route around the guard, which is the behavior we want.
- **Expected:** a write to a test file in the change's copy is allowed in Red; only `.hoshin.json`, the protected folders inside the repository, and the change folder are refused.
- **Cause:** `GuardStepEvaluator.CheckBuildTargetPath` (`src/Hoshin.Cli/Hooks/GuardStepEvaluator.cs:18-19`) calls `ProtectedPaths.IsProtectedDirectoryPath` on the absolute path, which refuses any path containing `\.hoshin\`, `\.git\`, `\.agents\` or `\.claude-plugin\` anywhere. Every change's copy lives at `<workspace>\.hoshin\copies\<change>\` (`ChangeLocator.CopiesFolder`), so every file in it matches. The check that is right for this, `ProtectedPaths.IsProtectedDuringBuild(relativePath, repoRoot, changeFolder)`, tests the path relative to the repository root, and the library's `TaskEvaluator` (`src/Hoshin.Workflow/Engine/TaskEvaluator.cs:329`) already uses it. The guard is the only caller of the absolute-path check.
- **Why no test caught it:** the guard's unit tests write into repositories that don't sit under a `.hoshin` folder, and the acceptance harness does its task work directly, not through PreToolUse writes, so no test sends a guarded write into a copy. The same false match would hit any repository checked out under a folder named `.git`, `.agents` or `.claude-plugin`.
- **To address:** test first: in a single-repo workspace with a copy, a Write to a test file under the copy is allowed during Implement, while writes to `<copy>/.hoshin.json`, `<copy>/.git/…`, `<copy>/.hoshin/…` and the change folder are still refused. Then make `CheckBuildTargetPath` take the path relative to `repo.Root` and call `IsProtectedDuringBuild`, and decide what a path outside the repository root gets (today it passes unless it happens to contain a protected folder name). Check the guard's shell-write path for the same absolute-path match.
- **Fixed during the run** (the engineer's call, since the run could not pass T1 otherwise), on the local branch `fix/guard-copy-paths`:
  - `ProtectedPaths.IsProtectedDirectoryPath(fullPath, repoRoot)` now judges only the part of the path below the repository root, and a path outside the root whole. Its only caller is `CheckBuildTargetPath`, which serves both file-edit tools and shell redirect targets, so the shell path is covered by the same change. The messages are unchanged.
  - Test first: `tests/Hoshin.Tests/Unit/GuardCopyPathTests.cs`. A repository under `ws/.hoshin/copies/c1` may write `test/t1.test.mjs` during Implement (red before the fix, with the protected-folders message). `.git/`, `.hoshin/` (the change folder there), `.agents/`, `.claude-plugin/`, `.hoshin.json` and another copy beside it are still refused.
  - The reviewer replaced `hoshin.dll` and `Hoshin.Workflow.dll` in `~/.claude/plugins/cache/hoshin-net/hoshin/2.0.0/lib`. **That is not where the hooks run** (see the rules above), so attempt 2 ran the original 2.0.0 build.
  - Verification: the 7 new tests, all 42 guard tests, and the full suite (459 of 460; the black-box suite `branches.test.mjs` hit its 10-minute limit under the full suite's load, then passed when its shard ran alone in 9m47s). That limit is a gate that fails on a slow machine rather than on a defect; worth a look on its own.
  - **That fix did not work.** T1's attempt 2 was refused exactly like attempt 1, by the patched build: Edit with the protected-folders message, and Bash with "This command combines a write operation with protected git/hoshin state tokens". The run then parked after 3 stops without taking the step, with T1 at attempt 3 of 3 and that attempt unspent. The engineer's session wrote the test in a scratch clone meanwhile (Mongo passes 5 of 5; Postgres not run, Docker was down).
  - **Why the first fix missed:** `GuardCopyPathTests` called `CheckBuildTargetPath` directly with a repository rooted at the copy. The real guard never does that from a single-repo session, so the test proved a function, not the guard. The real path has three more checks with the same flaw:
    1. `GuardCommand.ResolveBuildTargetRepo` retargets the build to the session's repository. A single-repo session runs in the master (`D:\Repos\shokunin`), so the build was judged against the master's root, every path in the copy was "outside the repository", and the absolute-path check refused it.
    2. `ProtectedRunDirs` (`GuardCommand.cs`, the shell check before the per-target check) matches `\.hoshin\` anywhere in the command text.
    3. `GuardTamperingProtection.HoshinStateTokenRegex` (a static rule, before any step rule) matches the token `.hoshin` anywhere in a writing command.
  - **Second fix**, same branch: a session in the master builds in the change's checkout (`ResolveBuildTargetRepo` keeps the run's repository when the session is in the master's main checkout), and the guard rewrites the checkout's absolute path in a shell command to `.` (Windows, forward-slash and Git Bash forms) before any shell rule reads it. The run state in the master's `.git/hoshin`, the change folder, `.hoshin.json` and git mutations stay refused.
  - **Test first, this time end to end:** `tests/Hoshin.Tests/Unit/GuardSingleRepoCopyTests.cs` builds a single-repo workspace, starts a change (so a real copy exists under `<workspace>/.hoshin/copies`), runs `/hoshin:build` from the master, then calls the guard exactly as Claude Code does, with the session in the master. Before the fix it failed with both messages the run saw; after it, Write, Edit and shell writes of the test in the copy pass, and the protected paths and `git commit` are still refused. 112 guard, hook, session and resolution tests pass. Full suite: 461 of 463; the two failures are black-box suites that hit the 10-minute limit (`branches.test.mjs` again, and `state.test.mjs`), neither of which calls the guard, while the black-box suites that do (`commit`, `gate`) passed. The 10-minute limit is now two suites deep, so it belongs on the list as its own item. **Resolved after the escape hatches (2026-11-30):** CI was never near it. On the last CI run the slowest suite was `state.test.mjs` at 3.7 minutes on Windows and 0.9 on Ubuntu, while this machine took 9 to 17 minutes for the same shards under memory pressure. The limit is a hang detector, so it is now 20 minutes, with the reason next to it in `BlackBoxConformanceTests`.
  - **Installed into the cache again at 12:38, which again did not reach the session:** attempt 3 (20:18 UTC) ran the original build too and was refused with the same two messages, so T1 failed 3 attempts on "no working-tree changes" and the run stopped. The reviewer's smoke test (the dll answers `{}`) proved only that the file loads, not which file the hooks run. At 15:28 local the fixed build was put where the hooks do run, `artifacts/claude-code/lib` (originals kept as `*.orig`). It is not yet confirmed by a real edit in a live build step.
  - **Lesson for the gaps:** no test anywhere ran the guard from a single-repo session against a copy. The acceptance harness's `BuildsHere` knows single-repo builds happen in the copy, but it does task work directly instead of through guarded tool calls.
  - Left as found: `.hoshin.json` in the repository root is refused during Implement only by the Red rule (no test written yet), not as a protected path; `TaskEvaluator` refuses it at commit. Worth aligning when the guard gets its proper task (R16).

## F4 · A tool bug exhausts a task, and nothing resets it

- **Step:** `/hoshin:build`, T1, attempt 3.
- **What happened:** all three attempts were refused by the guard (F3), so the subagent changed nothing and every verdict was "no working-tree changes were made for T1". After the third, the Stop hook said "The run stopped: T1 failed 3 attempts", `run.json` was removed and `step.json` reads `Done`.
- **Expected:** an attempt the hoshin tooling made impossible is not the task's failure; and once a task is exhausted, the engineer has a typed way to give it more attempts or restart it.
- **Confirmed:** hoshin counts the stopped change as finished. `/hoshin:fix --reject <change>` was refused because the change is "already finished, ended by T1 failing its three attempts", so a stopped build can be neither rejected nor resumed; the only way out is the CLI's `hoshin change remove --change <c> --abandon`, which the skills don't offer. A failed build and a done build look the same (`step.json` reads `Done`). Then `change remove --abandon` refused too: it won't remove a change whose branch has commits not on `main` (here the accepted intent, spec, plan and the drafted fix), and it has no override. So a stopped change has no exit at all short of deleting its branch by hand, which bypasses hoshin's own clean-up of the copy and its state. The run left the old change in place and started a new one beside it. The engineer removed it by hand (worktree and branch). That left hoshin's own state behind in `shokunin/.git/hoshin`: the old change's ledger folder `shokunin/2026-11-28-45-…/` and a `step.json` that still reads `Done`.
- **To address:** decide (engineer) whether guard refusals during an attempt count against it; give a stopped build its own state, distinct from done, with a typed way to retry the task or abandon the change (B15, reject and abandon).

## F5 · The Red rule judges paths outside every repository

- **Step:** `/hoshin:build`, T1, between attempts.
- **What happened (reported by the session):** a Write of the test file to the session's scratchpad (`C:\Users\…\Temp\claude\…\scratchpad\t1\…\EscalationCancelOnExitTests.cs`) was refused with "Write the failing test for T1 first; production files may only change after a test file has been written".
- **Expected:** the build guard judges only the build's repository; a path outside it is not a production file.
- **To address:** in `GuardStepEvaluator.CheckBuildTargetPath`, decide what a path outside the repository gets before the Red rule runs; a guard test for a write outside the root during Implement.

## Decisions taken during the run

### D13 — What is the guard for?

**Answer: (b), cut it to the rules nothing else catches.** Decided by the engineer, 2026-11-28, after F3 ended T1. The test for every rule is the one from jig's guard (yokoten, `guard-only-what-has-no-other-backstop`): *if this rule were removed, what would go red?* If nothing would, the guard keeps it. If the library's commit checks would, the guard drops it, because there it adds friction without adding coverage, and in this run that friction ended a change. DESIGN.md already calls the shell guard "a fast-path speed bump"; this makes the code agree. It replaces round 3's R16 ("Narrow the guard").

The inventory below is read from the code (`GuardCommand`, `GuardTamperingProtection`, `GuardStepEvaluator`, `TaskEvaluator.ValidatePreConditions`). It is a starting point, not settled: **a rule is deleted only after a test shows its backstop going red** for the thing the rule used to refuse. That is the lesson of F3: the first fix trusted a function nobody had run on the real path.

| Rule | Refuses | What goes red without it | Verdict |
| :--- | :--- | :--- | :--- |
| `git push`, inline git aliases | pushing outside `change.done` | nothing: it leaves the machine | keep |
| `gh pr …`, `gh api` writes, MCP push and remote-write tools | changing GitHub outside `change.done` | nothing: it leaves the machine | keep |
| `baseline approve`/`retake` | the agent approving a failing check | nothing: it is the engineer's decision | keep |
| `--no-verify`, `core.hooksPath` | skipping the repository's own git hooks | nothing: hoshin's commits would skip them silently | keep |
| writes to `<git-common-dir>/hoshin` (run, step, ledger), by resolved path | faking the run's state or verdicts | only `run.json` deletion is detected (`DetectMissingRunMarkerTampering`); ledger edits are not | keep, by path only |
| `.claude/settings*`, `.claude/hooks/`, `.git/hooks/` | switching off hoshin's or the repository's hooks mid-run | nothing during the run | keep |
| `intent/hooks/`, a system's `hooks.json`/`hooks/` | writing scripts hoshin's events run | nothing found; check whether events read them from the base branch | keep until checked |
| `HoshinStateTokenRegex` (`.git`, `hoshin`, `run.json`… anywhere in a writing command) | any writing command that names those tokens | the path rule above covers the real state | drop (caused F3) |
| `ProtectedRunDirs` and `CheckBuildTargetPath`'s protected folders (`.hoshin`, `.git`, `.agents`, `.claude-plugin`) | writes to those folder names | `TaskEvaluator` refuses protected paths at commit ("modified protected workflow files") | drop (caused F3) |
| change folder during a build | editing intent, spec, plan, `change.jsonc` | `TaskEvaluator`'s protected-path check includes the change folder | drop |
| `.hoshin.json`, `change.jsonc` static regexes | editing the marker or the change record | protected at commit; the marker's hooks and naming are read from the base branch | drop |
| `git add`/`commit`/`reset`/`stash`… by hand during a build | the agent committing or moving HEAD | `WorkflowHeadGuard` ("HEAD moved outside the workflow") and the staged-index refusal fail the attempt | drop |
| Red phase: no production edit before a test edit | writing code before the test | the verdict's Red check ("not observed: no test commit") | drop (caused F5) |
| no-test task may not change tests | tests in a task with `"test": null` | not found yet | check, then decide |
| document steps: only the one document, no git by hand | stray writes while a document is written | not found: stray files would stay uncommitted | keep until checked |

**Cost to accept:** a dropped rule means the model finds out at the verdict instead of at the write, so a model that commits by hand or edits a protected file loses that attempt. That is the model's own mistake, which is what attempts are for; F4 is about attempts lost to *hoshin's* mistakes.

**When:** after the run, as one task: the end-to-end guard gate first (every write a task does goes through a real PreToolUse in a single-repo workspace with a copy and in a multi-repo workspace, against the packaged plugin from the folder Claude Code runs), then the backstop tests, then the deletions.

## F6 · A task that fixes a test can't be expressed, and the plan check doesn't notice

- **Step:** second #45 change (new session `c6ec2bcd…`, same change name), `/hoshin:build`, T1 attempts 1 and 2.
- **What happened:** both attempts' edits to `EscalationCancelOnExitTests.cs` were refused with "A task with no test must not change test files." Nothing changed in the working tree; T1 is at attempt 3 of 3, unspent.
- **Cause, in three layers:**
  1. The rewritten plan's T1 has no `"test"` field. Its test command is in the prose ("Run: `dotnet test … --filter …Decision_before_deadline`"), not in the task's jsonc block, so hoshin reads T1 as a task with no testable behavior (D5's first kind: configuration or documentation). T2 has the same shape.
  2. The plan check accepted it, although the contradiction is static: every file the task names is a test file (`tests/**`, `*Tests.cs`), and a no-test task may not change test files. The brief then told the agent "make the required non-test change without adding or modifying test files" for a task whose only file is a test. D5 allowed two kinds of test-light task, after the original: no test (configuration, docs) and only adding a protecting test. Only the first was built.
  3. The guard refused the edits before the verdict could. `TaskVerdictPolicy` already refuses test changes in a no-test task at the verdict ("order: a task with no test must not change test files"), so this guard rule has a backstop and is on D13's drop list.
- **No way to correct it mid-build:** reopening the plan is refused once the ledger has any verdict ("already has build work; settle or clear it before reopening"), nothing clears it, and `reopen` is not packaged as a skill (R19). A plan commit by hand would move HEAD and fail attempt 3 on "HEAD moved outside the workflow". So the change is stuck the same way as F4's.
- **Also:** the probe (write the test from the main session before dispatching) was not done this time; the session had been restarted and the instruction was not in its context. It would have shown the refusal without spending an attempt.
- **To address:** the plan check refuses a task with no `test` whose `files` are all test files, naming the field to add; the plan skill (B10) says the test command goes in `"test"`, never only in prose; decide D5's second kind (a task that changes only a test, where Red is a test failing for the right reason before the fix, or "not observed" with a reason); drop the guard rule per D13.
- **Built during the run** (the engineer's call: "I want this to go through hoshin completely"), on `fix/guard-copy-paths`, because a change that only fixes a test could pass in neither shape (a task with a test needs a production change, "order: no production file was added or modified"; a task without one may not touch tests):
  - D5's second kind, after the original: a task with a `test` command whose plan `files` are all test files changes only tests (`RedGreenPolicy.IsTestOnly`). Its verdict refuses any production change, needs Green in the working tree, commits one `test(<scope>): <title>` commit, needs Green at that commit, and records Red as `not observed: the task changes only tests`, which the build log carries. The brief says the task changes only tests. A task that names a production file still needs a production change. Test first: `tests/Hoshin.Tests/Unit/TestOnlyTaskPolicyTests.cs` (5 of 6 red before, all green after).
  - `reopen` packaged as a skill (R19's half), engineer-only like `accept`, `decline` and `done`: `skills/reopen/procedure.md`, the packager's skill list, and the skill lint and packaging tests. The engine's typed reopen already existed. It does not unstick a change like this one: reopening is still refused once the ledger has any verdict.
  - Installed by rerunning `packaging/package.ps1` (not by swapping dlls) and copying `artifacts/claude-code` over the plugin cache too, then checking both copies contain the reopen skill, the guard fix and the test-only policy.
  - Verification: full suite 467 of 469; the two failures were the black-box suites `state.test.mjs` and `branches.test.mjs` at their 10-minute limit under load, and both shards then passed alone (the shard holding `state.test.mjs` in 17m24s).
  - The plan for the third #45 change splits the old T2: T2 removes the trait (test-only), T3 updates the `ci.yml` comment (no test).
- **Left open:** the plan check still accepts a task with no `test` whose files are all tests (layer 2 above), and the reopen gate after build work (F4).

## F7 · Correcting the plan mid-build burns the task's attempts

- **Step:** third #45 change (`2026-11-28-45-retry-…`, session `0c1f4e8e…`), `/hoshin:build`, T1.
- **What happened:** attempts 1 and 2 failed at Green (F8: the test command's path). The engineer then typed `/hoshin:reopen plan`, which this time was allowed; the fix skill rewrote the plan (`17b527d` reopen, `491c251` draft, `3c8bc21` accept) and the build resumed T1 as attempt 3. The subagent's test passed ten times in ten from the repository root, but the verdict refused it with "git: HEAD moved outside the workflow", and the build stopped (`step.json` reads `Done`). The test change is still uncommitted in the copy.
- **Cause (read from the code):** `WorkflowHeadGuard.HasUnexpectedHeadMove` compares HEAD with the `StartHead` of the task's *first* issue (`ab45684`, before the reopen) and accepts only a HEAD that a passed verdict produced. Hoshin's own reopen, draft and accept commits are neither, so they read as tampering. And a re-accepted plan doesn't restart the tasks it changed: T1 kept its two failed attempts from a plan that no longer exists.
- **Why it surfaced now:** before F6 `reopen` was not packaged, so this path could not be reached from the plugin. Packaging it without a test of reopening during a build is the reviewer's miss.
- **Also seen:** reopen was refused after build work in F6's change but allowed here; the difference was not checked.
- **To address:** test first: a build whose plan is reopened and re-accepted after a failed attempt resumes the changed task as attempt 1 from the new HEAD, and the head guard treats hoshin's own document commits on the change folder as workflow commits.

## F8 · Where a single-repo app's test command runs

- **Step:** third #45 change, T1 attempts 1 and 2.
- **What happened:** the accepted plan named the test as `dotnet test tests/Shokunin.Statecharts.Durable.Tests …` and `files` as `tests/…`, relative to the app `engine`. Both attempts failed at Green with "MSB1009: Project file does not exist. Switch: tests/Shokunin.Statecharts.Durable.Tests": the command ran at the copy's root, not in `engine/`.
- **Contradiction:** the ledger records the app's path as `<copy>\engine`, and GRAMMAR says commands run "in the repository's folder (the app's folder in the single-repo layout)". The verdict runs the task's test at the repository root, so app-relative plans fail and root-relative plans (`engine/tests/…`) pass.
- **To address:** decide (engineer) which base a single-repo task's `files`, `test` and `compile` use, make the verdict, the guard, the plan check and the brief all use it, and have the plan check refuse a `files` path that does not exist on the base branch.

### D14 — Judge, recorder, or judge with appeals?

**Answer: a judge with appeals, where appeals stay rare because the plan is verified before the build.** Decided by the engineer, 2026-11-28, after F7. A system where every task needs an override will be rejected, and the recorder model is what the original did, where every task deviated. The engineer's diagnosis: the plan is the defect the rest of the workflow keeps patching. It is not verified for correctness, and an engineer can't be expected to verify it by reading, given how much an agent produces.

Of this run's findings, the last three changes died on plan defects that a machine could have caught at acceptance: F6 (a test-only task with no `test`), F8 (paths relative to the wrong base), and the third plan's T2 (a test change plus `ci.yml`, whose Red can't be observed). The first two changes died on hoshin's own defects (F1, F3, F4, F5, F7), which plan verification would not fix; those still need the escape hatches and the guard cut (D13).

**Direction, not yet designed:** the plan check verifies what a machine can check, and refuses back to the plan author, at no cost in attempts:
1. every `files` path exists on the base branch (or is declared new), against one decided base (F8);
2. the task's kind follows from its files and fields, and contradictions are refused: no `test` with only test files (F6), a test change plus a non-test file where Red can't be observed (T2);
3. every task's `test` command is rehearsed against the base at acceptance, so a wrong project path or a filter that matches nothing is a plan refusal, not a burned attempt.

The three plans from this run are its first test cases.

**Second layer (the engineer's question: why can't the skills have a review phase, like superpowers' `writing-plans`?):** they can, and today neither hoshin has one. Both plan procedures end by telling the engineer the plan is ready for review, which makes the engineer the plan's reviewer. Superpowers runs a self-review checklist and then a fresh reviewer subagent (completeness, spec alignment, decomposition, buildability, and "only flag what would break implementation"). In hoshin that becomes a hook-issued step between writing the plan and accepting it, built on the build's existing review machinery: a fresh subagent with no stake in the plan, briefed with the spec, the plan, the mechanical check's results, and hoshin's verdict rules, checks that each task's test proves the scenario it covers and that its Red can be observed the way the task says. Findings go back to the plan author automatically, for at most two rounds, and the engineer sees the plan with a short summary of what was checked and what changed. The same step fits the spec against the intent.

The two layers are not interchangeable. A reviewer reads a plan the way its writer did, so it would likely have passed F6 (a test command in the prose looks like a test command) and F8 (it would need the base rule that hoshin itself contradicts). The machine check can't judge whether a task's test proves its scenario. Mechanical check first, reviewer second.

**Order (engineer, 2026-11-28):** the mechanical plan check first, then the escape hatches, then the reviewer step. Run 2 stays in shokunin, as a different small change: one variable changes (the plan), not the environment too, and a new repository would stop at F1 (setup), which none of the three items fixes. A different repository comes in run 3, after setup (B09) is built.

**Built (PR 1 of (a)):** every task declares `kind` (`red-green`, `test-only`, `no-test`, `docs`) and its paths in `creates`, `updates` and `deletes`; `files` is gone; the grammar refuses a missing or unknown kind, a `test` that contradicts the kind, no path, a path not relative to the root, and a path listed twice; the engine chooses the verdict by kind alone (`TestOnlyPolicy` is its own policy, `docs` commits as `docs(...)`). Next (PR 2): the base-branch check (paths exist or don't, per list; test and compile paths resolve; path classes match the kind, with `docPatterns`) and root-relative paths everywhere (F8).

**Built (PR 2 of (a)):** `PlanBaseCheck` runs at the drafting Stop (full track and light track) and refuses: a `creates` path on the base, an `updates` or `deletes` path not on it, a `test`/`compile` path argument that is neither on the base nor created by the task (F8's `tests/…` from the app folder), one the task deletes, and path classes that don't fit the kind (F6's shape: `no-test` with a test path). `docPatterns` joins `testPatterns` in `.hoshin.json`. `red record` runs at the root. Not built: rerunning the check at acceptance (an engineer's hand edit between draft and accept goes unchecked, by the grammar too, which was already so), and rehearsing the test command (item 3 above).

### D15: How the escape hatches work

**Answer (engineer, 2026-11-29, each the recommended option):**

- **Restarts carry the budget.** A task's attempts count from its latest restart, and the head guard measures HEAD from it. A restart is a ledger record, which the path rule D13 keeps protects. It is not a commit trailer, which a model can type itself.
- **Reopen restarts every unfinished task.** Accepting a plan again after build work restarts every unfinished task that has started, from the new HEAD. Old and new plans are not diffed: the failures were against a plan that no longer exists, and only the engineer can trigger it. Tasks already logged stay done.
- **Retry adopts HEAD and names what it adopts.** `retry <task>` restarts from the checkout's current HEAD and lists the commits made since the task's last start, so the engineer sees what the task now builds on.
- **Abandon discards and prints how to recover.** It force-removes the copy, deletes the change branches and clears hoshin's state for the change. It prints each branch's tip and the discarded files, so `git branch <name> <sha>` brings a branch back. It still refuses while a pull request is open.
- **Override requires nothing, and the later gates still apply.** `override <task> "<reason>"` commits the task's working-tree changes as they are and logs a departure with the reason. `build.finish` checks and review still gate the change. Rerunning the rule the engineer is appealing would defeat the appeal.

**Found while designing:** "hoshin's errors never cost attempts" needs almost nothing new. An exception during evaluation already throws before any verdict is recorded. The attempts run 1 lost to hoshin went to guard rules that D13 drops (F3, F5) and to hoshin's own commits tripping the head guard (F7, fixed by restarts). That item becomes a test pinning "an exception records no verdict", plus the D13 cut.

**Built (PR 1 of (c)):** restarts (`WorkflowRestart`, `TaskAttempts`, `TaskRestarter`), the `Stopped` step, `retry` (driver `RetryTask`, engineer-only skill), and reopen during a build. The reopen gate read build work from the master's ledger only, so F6's change was refused and F7's allowed. That refusal is gone. **Not built:** post-build fix tasks (`FIX-*`) that use up their attempts still end in `Done(false)`. Abandon, override, the errors test and the D13 cut are PRs 2 to 4.

**Built (PR 2 of (c)):** `override <task> <reason>` (driver `OverrideTask`, engineer-only skill). It applies at `Stopped` and between attempts, because an attempt lost to a hoshin defect (F3, F5, F7) shouldn't have to burn the rest of the budget before the engineer can appeal. It commits the working tree as it is, adopts commits made since the task's start (an agent that committed by hand is what the head guard fails), and logs `departure: overridden by the engineer: <reason>`. It refuses protected paths: an override waives a verdict, not a document's acceptance. A plan edited in the working tree doesn't even reach that check, because the plan is then no longer accepted and the next step changes.

**Built (PR 3 of (c)):** `abandon` (driver `AbandonChange`, engineer-only skill), and `change remove --abandon` now discards instead of refusing work. It prints each deleted branch's tip and the discarded uncommitted files, and clears the change's ledgers, step and run. Still refused: a recorded pull request (whatever its state, because reading the state needs `gh`; a closed, unmerged pull request therefore still blocks abandon, which is a gap), and a product repository that has the change branch checked out. The hooks also refuse a session inside the copy, because Windows can't remove a session's working folder.

**Built (PR 4a of (c)):** "errors cost no attempt" had one real gap, found while writing its test. An exception before any commit records nothing, as D15 found. But an exception after the verdict policy's commits (Green at HEAD runs after the `test` and `<type>` commits) left them on HEAD, and the next judgement of the same attempt read hoshin's own commits as "HEAD moved outside the workflow" and charged the attempt. `TaskEvaluator` now undoes them with a mixed reset to the attempt's start when a policy throws. Tests: `HoshinErrorsCostNoAttemptTests`, the second red before the fix. Not covered: a throw while the build log entry is written, after the task's commits (the log file may already be appended in the change folder).

**Found for 4b, the guard cut:** D13's table is wrong in one row. It drops the build guard's `.git/` folder rule because `TaskEvaluator` refuses protected paths at commit, but that check reads `git status`, which never lists anything under `.git/`. Without the guard rule, an agent's edit to `.git/config` or `.git/info/exclude` would go unseen. So 4b writes a backstop test for each candidate, deletes a rule only when its test goes red somewhere else, and keeps the rest with the reason.

**Built (PR 4b of (c)), and how D13's table changed.** The engineer refined D13 before the cut (2026-11-29): delete the rules that refuse more than the verdict would, and keep the rules that run the verdict's own check earlier, because those block nothing the verdict would accept and deleting them only costs the model an attempt. `GuardBackstopTests` records each outcome:

| Rule | Outcome | Why |
| :--- | :--- | :--- |
| git by hand during a build (`add`, `checkout`, `stash`, `commit`, `reset`…) | **dropped** | a commit or reset moves HEAD, which the head guard fails (`EvaluateAndCommitTask_FailsWithoutCommitting_WhenHeadMovedOutsideWorkflow`); `add`, `checkout --` and `stash` change only the agent's own work. `push` stays refused (static rule) |
| Red phase: no production edit before a test edit | **dropped** | the verdict's Red proves the test fails without the change, whatever the write order (`Verdict_FailsATestThatPassesWithoutTheProductionChange`) |
| `ProtectedRunDirs` shell regex in a build | **narrowed to `.git/`** | `.agents/`, `.claude-plugin/` and `.hoshin/` inside the checkout are refused by the verdict (`Verdict_RefusesAProtectedFolderChange_TheShellRuleNoLongerStops`) and by the kept path rule; `.git/` has no backstop, because `git status` never lists it |
| `CheckBuildTargetPath`'s protected folders and the change folder | **kept** | the verdict's own check, by resolved path: it saves the attempt. D13 had it as drop; for `.git/` there is no backstop at all |
| no-test task may not change tests | **kept** | the verdict's own check (`NoTestPolicy`) |
| `HoshinStateTokenRegex` | **kept** | D13 had it as drop because "the path rule covers the real state". Its backstop test went the other way: `cd .git && cd hoshin && rm run.json` and `rm -r "$(git rev-parse --git-common-dir)/hoshin"` name the state indirectly, which no path rule can resolve, and nothing after the guard notices a deleted or edited ledger. F3's false positive came from the copy's own path, which the guard now reads as `.` |
| `.hoshin.json`, `change.jsonc`, hooks regexes | **kept, not checked** | not on 4b's list; that the marker's hooks are read from the base branch is still unverified |
| document steps | **kept, not checked** | as D13 said |

Not built: the end-to-end guard gate D13 asked for first (every write a task does, through a real PreToolUse against the packaged plugin, in a single-repo workspace with a copy and in a multi-repo one). The unit and harness-fixture tests cover the rules; whether the installed plugin routes every write through them is what run 2 shows.
