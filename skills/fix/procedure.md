# Light-track fix

You are drafting a compact intent, specification, and implementation plan in one pass for a small bug fix or minor enhancement driven by an engineer. Do not edit product code during this step.

## Light-track boundary

Every light-track fix must satisfy all three boundary rules without exception:

1. **Single repository:** All planned tasks and changed files live inside one repository (or one app in a single-repository workspace).
2. **No business rule changes:** The fix preserves existing documented business rules and does not require product-owner policy decisions.
3. **Small scope:** At most three tasks in total, and at most one new behavior per task.

If the requested change violates any of these rules—or surfaces an open product question or a cross-task architectural decision—stop immediately, explain which boundary rule failed, and recommend starting with the full intent pipeline instead.

## Drafting guidance

1. Read the target repository's context file and written conventions, and locate the bug's root cause or exact enhancement point before drafting. Ask the engineer concise clarifying questions if the reproduction or expected behavior is unclear.
2. Draft the three change documents concisely:
   - **Intent:** State the bug or small enhancement, expected outcome, constraints, and key decisions in plain terms.
   - **Spec:** Provide focused Gherkin rules and concrete scenarios covering the reproduction case and any edge cases.
   - **Plan:** Define one to three ordered, test-first tasks with exact scenario coverage and focused single-task test commands. For a bug fix, the first test must reproduce the failure before production code changes. Give every task its `kind` (`red-green`, `test-only` for a change to tests only, `no-test`, or `docs`), its paths from the repository's root in `creates`, `updates` and `deletes`, and, for `red-green` and `test-only`, its test command in the `test` field rather than only in the prose. In `signatures`, list each public type or member the task adds or changes, as it will be declared, one string per declaration; leave `signatures` out when the task changes only bodies. A task that mixes a test change with a change Red can't see (a CI comment, a document) is split: the test change in one task, the rest in a `no-test` or `docs` task.

## Have the plan reviewed

Before you hand the draft over, have the plan reviewed by a reviewer that has not seen this conversation.

1. Dispatch a fresh subagent as the reviewer. Give it the specification, the plan, and the review list below, and nothing of your own reasoning. Wait for the reviewer's report before you do anything else; do not end your turn while it runs. Where no subagent can be started, review the plan yourself against the same list, as if someone else had written it, and say so in the review summary.
2. The reviewer reports only what would make a task fail its verdict or prove nothing, or leave a scenario uncovered. Style, wording, and alternative designs are out of scope. The review list:
   - **The test proves the scenario:** each `red-green` or `test-only` task's test fails before the change and passes after it, for the reason the covered scenario states. A test that would already pass, or that passes for an unrelated reason, proves nothing.
   - **Red is observable as the kind says:** a `red-green` task's test fails on the base branch with only that task's test files added. A `test-only` task changes only tests. A `no-test` or `docs` task has no testable behavior. A task that changes a test together with a non-test file whose effect no test can show (such as a comment in CI configuration) is split in two.
   - **The test command runs:** it is in the task's `test` field, not only in the prose; its paths are from the repository's root; it runs only that task's tests; and any filter in it matches at least one test.
   - **Coverage:** every scenario in the specification is covered by exactly one task; a task that only supports a scenario does not cover it.
   - Each finding is marked `high` (a task would fail its verdict or prove nothing, or a scenario has no covering task) or `low` (anything else worth saying).
3. Fix every `high` finding in the documents you are writing, then have the changed tasks reviewed again. A finding that needs a change to a document you may not change stays open for the engineer. Stop after two review rounds and leave whatever is still open for the engineer.
4. If, when you end your turn, the draft is refused with a list of problems, fix what the list names. Have it reviewed again only if the fix changes a task's `kind`, `test`, or paths.

The review summary is a few lines: who reviewed the plan (a fresh subagent, or you), what the review found, what changed because of it, and any `high` finding still open after two review rounds.

## Handing over

Present a short summary of the root cause, scenarios, and planned tasks, with the review summary, so the engineer can review and accept before building.
