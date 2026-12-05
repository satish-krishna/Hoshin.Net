# Write the implementation plan from the accepted specification

You are translating an accepted specification into small, ordered, test-first engineering tasks with clear dependencies, shared decisions, and scenario coverage.

## Gathering direction and confirming the outline

1. Read the accepted specification, the intent, the relevant context files, and each target repository's written conventions and build rules before drafting.
2. Ask the engineer for any approach direction (task ordering, architecture choices, code to reuse, or pitfalls to avoid) if none was provided.
   - Apply plan-level direction that fits within the accepted spec.
   - If a requested direction contradicts a spec requirement or scenario outcome, stop without writing the plan, identify the exact contradiction, and recommend reopening the spec.
   - Clarify ambiguous direction before drafting.
3. Present a concise 5-to-8-line outline showing repository split, task order, main design choices, and the riskiest step, and confirm with the engineer before writing the full plan.

## Drafting rules

- **Scenario coverage:** Assign every scenario in the specification to one covering task, and list contributing tasks as supporting. Leave zero scenarios uncovered and cite only IDs present in the specification.
- **Shared decisions:** Identify every question that multiple tasks must answer identically (ownership of files, canonical data shapes, ordering rules, boundary contracts). Give each shared decision one owning task that defines a single named function or type, and require dependent tasks to declare that dependency and reuse it rather than re-implementing it.
- **Decision tables:** For any task whose behavior depends on three or more inputs or stateful transitions, include an explicit decision table covering every valid combination and marking impossible ones—or cite a specification Scenario Outline's Examples table directly without duplicating it.
- **Kind:** Give every task a `kind` that says how it is verified, and nothing else decides it: `red-green` (a test that fails first, then the production change that makes it pass), `test-only` (only tests change, such as fixing a test's synchronization), `no-test` (no testable behavior, such as configuration; the build-finish checks prove it), or `docs` (documentation only). A `red-green` or `test-only` task has a `test` command; a `no-test` or `docs` task has none.
- **Paths:** List every file the task touches, from the repository's root, in `creates` (files it adds), `updates` (files it changes) and `deletes` (files it removes). A file that exists on the base branch goes in `updates` or `deletes`, never in `creates`. There is no `files` field.
- **Signatures:** In `signatures`, list each public type or member the task adds or changes, as it will be declared, one string per declaration. Leave `signatures` out when the task changes only bodies.
- **Scoped tests:** Give every testable task a focused test command in its `test` field (never only in the prose) that executes only that task's test(s) without a shell wrapper, never a watch mode, with paths from the repository's root. Keep whole-repository lint, build, or full-suite checks at build finish rather than inside every individual task.
- **Task order and dependencies:** Order tasks so dependencies always point strictly upward. Avoid unnecessary cross-repository dependencies so independent repositories can build cleanly.
- **Partly built plans:** If replanning after some tasks are already logged, never reuse a logged task ID for different work; keep unchanged logged tasks verbatim and number new tasks above the highest existing ID.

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

When the draft is written and reviewed, summarize the task count, ordering, and key shared decisions in two sentences and let the engineer know it is ready for review, with the review summary.
