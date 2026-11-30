# Plan review before acceptance Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The plan and fix skills tell the author to have the drafted plan reviewed by a fresh subagent before handing it to the engineer, and to report what the review found.

**Architecture:** Text only. One section, word for word the same, goes into `skills/plan/procedure.md` and `skills/fix/procedure.md`, followed in each by a new `## Handing over` section that carries the closing summary line. Every host reads these files: the packaged skills (through `references/procedure.md`) and the driver (`WorkflowBriefs.LoadRoleProcedure`). A unit test keeps the two copies identical.

**Tech Stack:** Markdown skill procedures, xUnit (.NET 10).

**Spec:** `docs/superpowers/specs/2026-11-30-plan-review-design.md`

## Global Constraints

- No change to `WorkflowBriefs`, the engine, the driver contracts or packaging.
- Skill text must pass `AuthoringAndReviewHookTests.AllSkills_PassStrictLint_NoYamlNoCliNoHarnessToolNames`: no YAML front matter, no `hoshin <cli>` or `git <verb>` mentions, no harness tool names (`` `Agent` ``, `invoke_subagent`, `Bash`, `read_file`, …). "subagent" is allowed.
- Files are CRLF. US English. No hard wraps in markdown.
- Procedures don't name run 1's finding IDs (F6, F8, T2); they say the rule in plain words.
- Commits end with the two attribution lines (`Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`, `Claude-Session: https://claude.ai/code/session_015r2zzTJt6LyvAqrQF67W8U`).

## Review Focus

- **The two copies drift.** Someone edits the review list in one procedure only. The test compares the sections word for word, after normalizing line endings.
- **A forbidden word slips into the new text** (for example "Bash" or a backticked tool name). The existing lint test runs as part of Task 1's verification.
- **The packaged bundle loses the section.** The packaging test compares each bundle's `references/procedure.md` with the source; it runs in Task 1's verification.
- **The fix procedure's numbered steps still end with the old "Present a short summary" step**, so the author hands over before the review. The test asserts that the old step 3 is gone and that `## Handing over` comes after the review section.
- None found beyond these for a text-only change.

---

### Task 1: The review section in both procedures

**Files:**
- Create: `tests/Hoshin.Tests/Unit/PlanReviewProcedureTests.cs`
- Modify: `skills/plan/procedure.md` (replace the closing paragraph "When the draft is written, summarize…" at the end)
- Modify: `skills/fix/procedure.md` (remove step 3 of "Drafting guidance"; append the two sections)
- Modify: `docs/superpowers/specs/2026-11-30-plan-review-design.md` (one wording fix, Step 6)
- Modify: `CHANGELOG.md`, `docs/review/REAL-RUN-1.md` (Step 6)

**Interfaces:**
- Consumes: nothing.
- Produces: the heading `## Have the plan reviewed` and the heading `## Handing over`, in both procedures, in that order and at the end of each file.

- [ ] **Step 1: Write the failing test**

`tests/Hoshin.Tests/Unit/PlanReviewProcedureTests.cs`, namespace `Hoshin.Tests.Unit`, `public sealed class PlanReviewProcedureTests`. Repo root the same way as `SingleOwnerAndEnumTests` (`Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."))`). A private helper `static string Read(string role)` reads `skills/<role>/procedure.md` and replaces `"\r\n"` with `"\n"`. A private helper `static string Section(string text, string heading)` returns the text from the line `## <heading>` up to (not including) the next line starting with `## `, or to the end; it fails the test (`Assert.Fail`) when the heading is missing.

```csharp
[Fact]
public void PlanAndFix_CarryTheSameReviewSection()
{
    var plan = Section(Read("plan"), "Have the plan reviewed");
    var fix = Section(Read("fix"), "Have the plan reviewed");
    Assert.Equal(plan, fix);
    Assert.Contains("fresh subagent", plan);
    Assert.Contains("**The test proves the scenario:**", plan);
    Assert.Contains("**Red is observable as the kind says:**", plan);
    Assert.Contains("**The test command runs:**", plan);
    Assert.Contains("**Coverage:**", plan);
    Assert.Contains("`high`", plan);
    Assert.Contains("`low`", plan);
    Assert.Contains("two review rounds", plan);
}

[Theory]
[InlineData("plan")]
[InlineData("fix")]
public void Procedure_HandsOverAfterTheReview_WithTheReviewSummary(string role)
{
    var text = Read(role);
    var review = text.IndexOf("\n## Have the plan reviewed\n", StringComparison.Ordinal);
    var handover = text.IndexOf("\n## Handing over\n", StringComparison.Ordinal);
    Assert.True(review > 0, "review section missing");
    Assert.True(handover > review, "Handing over must come after the review section");
    Assert.Contains("with the review summary", Section(text, "Handing over"));
}

[Fact]
public void FixProcedure_NoLongerHandsOverInsideDraftingGuidance()
{
    Assert.DoesNotContain("3. Present a short summary", Read("fix"));
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test tests/Hoshin.Tests --filter "FullyQualifiedName~PlanReviewProcedureTests"`
Expected: FAIL. All four cases fail: the section is missing from both procedures, and the fix procedure still has step 3.

- [ ] **Step 3: Add the sections to both procedures**

In `skills/plan/procedure.md`, replace the final paragraph ("When the draft is written, summarize the task count, ordering, and key shared decisions in two sentences and let the engineer know it is ready for review.") with the review section, then:

```markdown
## Handing over

When the draft is written and reviewed, summarize the task count, ordering, and key shared decisions in two sentences and let the engineer know it is ready for review, with the review summary.
```

In `skills/fix/procedure.md`, delete step 3 of "Drafting guidance" ("3. Present a short summary of the root cause, scenarios, and planned tasks so the engineer can review and accept before building."), then append the review section and:

```markdown
## Handing over

Present a short summary of the root cause, scenarios, and planned tasks, with the review summary, so the engineer can review and accept before building.
```

The review section is the same in both files. This is the exact copy, fixed by the design:

```markdown
## Have the plan reviewed

Before you hand the draft over, have the plan reviewed by a reviewer that has not seen this conversation.

1. Dispatch a fresh subagent as the reviewer. Give it the specification, the plan, and the review list below, and nothing of your own reasoning. Where no subagent can be started, review the plan yourself against the same list, as if someone else had written it, and say so in the review summary.
2. The reviewer reports only what would make a task fail its verdict or prove nothing. Style, wording, and alternative designs are out of scope. The review list:
   - **The test proves the scenario:** each `red-green` or `test-only` task's test fails before the change and passes after it, for the reason the covered scenario states. A test that would already pass, or that passes for an unrelated reason, proves nothing.
   - **Red is observable as the kind says:** a `red-green` task's test fails on the base branch with only that task's test files added. A `test-only` task changes only tests. A `no-test` or `docs` task has no testable behavior. A task that changes a test together with a non-test file whose effect no test can show (such as a comment in CI configuration) is split in two.
   - **The test command runs:** it is in the task's `test` field, not only in the prose; its paths are from the repository's root; it runs only that task's tests; and any filter in it matches at least one test.
   - **Coverage:** every scenario in the specification is covered by exactly one task.
   - Each finding is marked `high` (the task would fail its verdict or prove nothing) or `low` (anything else worth saying).
3. Fix every `high` finding in the plan, then have the changed tasks reviewed again. Stop after two review rounds and leave whatever is still open for the engineer.
4. If the plan's checks refuse the draft after the review, fix what they name. Have it reviewed again only if the fix changes a task's `kind`, `test`, or paths.

The review summary is a few lines: who reviewed the plan (a fresh subagent, or you), what the review found, what changed because of it, and any `high` finding still open after two review rounds.
```

Keep both files CRLF (edit with the Edit tool, or a node script that writes `\r\n`).

- [ ] **Step 4: Run the tests to verify they pass, with the lint and packaging tests**

Run: `dotnet test tests/Hoshin.Tests --filter "FullyQualifiedName~PlanReviewProcedureTests|FullyQualifiedName~AuthoringAndReviewHookTests|FullyQualifiedName~SingleOwnerAndEnumTests"`
Expected: PASS, with no failures.

- [ ] **Step 5: Commit**

```bash
git add tests/Hoshin.Tests/Unit/PlanReviewProcedureTests.cs skills/plan/procedure.md skills/fix/procedure.md
git commit -m "feat(skills): the plan and fix skills have the plan reviewed before handing it over"
```

- [ ] **Step 6: Docs**

- Design doc, "Design" paragraph: replace "the packaged skill, the hooks (which hand the procedure to the author) and the driver" with "the packaged skill, which hook hosts load when the engineer invokes it, and the driver". Hooks don't hand the plan procedure over; the skill wrapper does.
- `CHANGELOG.md`, under `## [Unreleased]` → `### Added`, as the last bullet:

  ```markdown
  - **The plan and fix skills have the plan reviewed before handing it over (D14, second layer).** The author dispatches a fresh subagent with the spec, the plan and a review list (the test proves the scenario, Red is observable as the kind says, the test command runs, every scenario has one task), fixes `high` findings for at most two rounds, and hands over with a review summary. Instructions only: nothing enforces it, and a host that can't start a subagent reviews the plan itself.
  ```
- `docs/review/REAL-RUN-1.md`, a new paragraph right after "**Built (PR 2 of (a)):** …" and before "### D15": `**Built ((b), instructions only, engineer 2026-11-30):** the plan and fix procedures gain "Have the plan reviewed": a fresh subagent reviews the draft against four checks before the engineer sees it, at most two rounds, and the handover carries a review summary. No engine step or gate (approach B); on the driver's MAF host the plan agent will likely review its own plan. Run 2 reads the review summaries to judge how often the review finds real defects, which decides whether the enforced step (A) is worth building.`
- Commit: `docs: record the plan review in the changelog and run 1 notes`.
