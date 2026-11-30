# Plan review before acceptance (design)

Status: approved by the engineer, with the review placed in the skill procedures. Item (b) of real run 1's order (D14, "Second layer", in `docs/review/REAL-RUN-1.md`).

## Intent and why

The plan is the defect the rest of the workflow keeps patching. In run 1, three changes died on plan defects (F6, F8 and the third plan's T2). The mechanical plan check (#14, #15) now catches the ones a machine can. What's left needs judgment: does each task's test prove the scenario it covers, and can its Red be observed the way the task says? The engineer can't be expected to check that by reading. So a reviewer with no stake in the plan reads it before the engineer is asked to accept it, findings go back to the author, and the engineer gets the plan with a short summary of what was checked and what changed.

## Decisions (the engineer's)

- **Scope:** the plan, on both tracks. On the light track, the reviewer reads the spec and the plan the fix skill wrote, before `fix --accept`. Run 1's plan defects were all light-track plans, so the full track alone would have missed every one. The spec is not reviewed against the intent.
- **Approach: instructions only (B).** No engine step and no acceptance gate. The author is told to have the plan reviewed before ending its turn.
- **Placement: in the skill.** The plan and fix procedures (`skills/plan/procedure.md`, `skills/fix/procedure.md`) tell the author to dispatch a fresh subagent that reviews the draft, the way superpowers' writing-plans skill has its plan reviewed. The reviewer is a self-review in a clean context, not an independent judge. On the driver's Microsoft Agent Framework host, which has no way to start a second agent, the same agent will likely do the review itself; the engineer accepts that for now.
- **Purpose:** measure how often the review finds real defects before weighing another agentic step (A).

## Approaches considered

- **A. A workflow step.** The engine issues "review the plan" before "await acceptance" whenever the draft at HEAD has no review. Enforced in every host. Costs a new step kind, hook text, a driver role and light-track wiring, a project of a few PRs.
- **B. Instructions only (picked).** The plan and fix skills tell the author to get a fresh review before ending its turn. Cheap, and it reaches every host that loads the skill's procedure: the packaged skill on hook hosts and the driver's role instructions. Nothing enforces it: an author can skip it, and an author with no way to start a second agent reviews its own plan. The engineer chose it knowing that, as the cheap way to learn in run 2 whether a reviewer catches real plan defects before building A.
- **C. A gate without a step.** `accept` is refused until a review exists for the draft's commit. Enforced, but found out only at acceptance, and the engine still can't tell the host what to run.

## Design

One new section, **"Have the plan reviewed"**, in both `skills/plan/procedure.md` and `skills/fix/procedure.md`, before each one's closing summary line. Every host reads the procedure: the packaged skill, which hook hosts load when the engineer invokes it, and the driver (which loads `skills/<role>/procedure.md` as the role's instructions). The section is inline in each procedure, not in a separate prompt file, because the driver loads only `procedure.md`. It says:

1. When the draft is written, give it to a fresh reviewer that hasn't seen this conversation: a subagent, where the environment can start one. The reviewer gets the spec, the plan, and the review list below, and nothing of the author's reasoning. Where no second agent can be started, review the plan yourself against the same list, as if someone else had written it, and say so in the summary.
2. **The review list** (the reviewer reports only what would make a task fail its verdict or prove nothing; style and wording are out of scope):
   - **Test proves the scenario:** each `red-green` or `test-only` task's test fails before the change and passes after it, for the reason the covered scenario states. A test that would already pass, or that passes for an unrelated reason, proves nothing.
   - **Red can be observed as the kind says:** a `red-green` test fails at the base with only the task's test files added. A `test-only` task changes only tests. A `no-test` or `docs` task has no testable behavior. A task that changes a test together with a non-test file whose effect a test can't show (the third plan's T2: a test plus `ci.yml`) is split.
   - **The test command runs:** it's in the task's `test` field, never only in the prose (F6). Its paths are from the repository's root (F8). It runs only that task's tests, and a filter in it matches at least one test.
   - **Coverage:** every scenario of the spec is covered by exactly one task.
   - **Severity:** each finding is `high` (the task would fail its verdict or prove nothing) or `low` (everything else worth saying).
3. Fix every `high` finding in the plan, then have the changed tasks reviewed again. At most two review rounds; after the second, stop and leave what's still open for the engineer.
4. In the end-of-turn message, after the existing two-sentence summary, tell the engineer in a few lines: who reviewed it (a fresh reviewer, or the author itself); what the review found; what changed because of it; and any `high` finding still open after two rounds. This message is run 2's record of whether the review was worth it.

The mechanical check still runs when the turn ends, after the review. If it refuses the draft, the author fixes what it names; that fix isn't reviewed again unless it changes a task's `kind`, `test`, or paths.

Each procedure's closing line (the plan's "let the engineer know it is ready for review", the fix's short summary for the engineer) gains "with the review summary". The procedures stay free of harness tool names, as the skill lint requires: "dispatch a fresh subagent" is allowed, `Agent` and `invoke_subagent` are not. `WorkflowBriefs` is unchanged.

## Non-goals

- Enforcing the review, or recording it in the ledger or a committed file. A file the author writes in the change folder would show up as an unrecorded document change on the light track (fix row 3).
- Reviewing the spec against the intent.
- Any engine, brief, step, driver-contract or packaging change beyond the procedure text.

## Anti-goals

- A reviewer that reports style, wording or alternative designs. That's noise that sends a sound plan back and costs a round.
- Text that names a harness's tools (`Agent`, `invoke_subagent`). The skill lint refuses it, and the driver's hosts have different tools.

## Left to the builder

- The exact wording of the section, within the points above.
- Tests: a test asserts both procedures carry the same review section, word for word, with its four checks, so the two copies can't drift. The skill lint and packaging tests pass with the procedure edits.

## How run 2 judges it

Run 2 reads the review summary in each plan's end-of-turn message. If reviews find real defects that would have failed a verdict, A (the enforced step) is worth building. If they find nothing, or authors skip the review, B was the cheap way to learn that.
