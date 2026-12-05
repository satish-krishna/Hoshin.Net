---
name: build
description: Builds a change from its accepted spec to a pull request — branch, test-first code with every test tagged by the scenario it proves, the checker, an independent review against the repository's guidelines, and the pull request. Use when the engineer asks to build a change whose spec is accepted.
---

# Build the change

The spec says what to build. How to build it is yours: there is no plan to follow and no one checking each step. This is the workflow around the work, and the pull request's CI is where it is checked.

## 1. Start

1. Read the change folder (`intent/<system>/changes/<change>/`): `intent.md` and `spec.md`, whose `status` should be `accepted`. If it is still `draft`, ask the engineer whether it was accepted before you start. Read the system's context files.
2. Read the repository's written guidelines before you write code: `AGENTS.md`, `CLAUDE.md`, `CONTRIBUTING.md` and the documents they point to, `.editorconfig`, and the CI workflows, so you know what CI will hold you to.
3. Branch off the latest base branch, named as the repository's conventions say (otherwise `feat/<change>`). The intent and spec commits go on this branch if they are not on the base branch already.
4. If the spec cannot be built as written (two scenarios contradict, or a product decision is missing), stop and tell the engineer which scenarios and why. Engineering choices are yours to make; product decisions are not.

## 2. Build test first, scenario by scenario

For each scenario of the spec:

1. Write a test that proves it, and tag the test with `<change>/<scenario ID>`. A Scenario Outline is one test run over its examples, tagged with the outline's ID. A test may name more than one scenario if it proves each.
2. Run it and see it fail for the reason the scenario states: a missing behavior, never a typo or a setup error.
3. Make the smallest change that makes it pass, then run the tests around it.
4. Commit in small steps as the repository's commit conventions say.

How to tag a test, so the checker finds `<change>/<scenario ID>` in a test file:

| Framework | Tag |
|---|---|
| xUnit | `[Trait("Scenario", "greet-by-name/R1.1")]` |
| NUnit | `[Property("Scenario", "greet-by-name/R1.1")]` |
| MSTest | `[TestProperty("Scenario", "greet-by-name/R1.1")]` |
| Jasmine, Jest, Vitest (Angular) | in the name: `it('greets a plain name [greet-by-name/R1.1]', …)` |
| Reqnroll, SpecFlow | a tag on the scenario: `@greet-by-name/R1.1` |

Build what the spec asks and nothing more. When you find something the spec should have asked for, or make an engineering decision the spec leaves open, note it for the pull request instead of growing the change.

## 3. Check

1. Run the full build and test suite the way the repository's CI does, with no warnings it would fail on.
2. Run the checker on the change folder, with the tests:

   ```
   dotnet <this skill's base directory>/../../scripts/check.cs intent/<system>/changes/<change> --tests .
   ```

   It checks the shape of the intent and spec, that every scenario is named by a test, and that no test names a scenario the spec lacks. Fix everything it prints until it prints none. If the repository's CI does not run it yet, say so in the pull request: the README of this plugin has the workflow to add.

## 4. Review

1. Dispatch a fresh subagent as the reviewer, with the `review` skill. Give it the change folder, the base branch, and nothing of your own reasoning. Wait for its report.
2. Fix every `high` finding, and every `medium` one that is cheap to fix, then go through step 3 again. If the fixes were more than small, have the change reviewed once more. Stop after two review rounds.
3. Commit `review.md`, the reviewer's file in the change folder.

## 5. Hand over

1. If the engineer has not asked you to open a pull request, ask before you push.
2. Push the branch and open the pull request with a title in the repository's convention. The description holds:
   - what the change does, in a few lines from the intent;
   - each scenario and the test that proves it;
   - the engineering decisions you made that the spec left open, and anything you think the spec should have asked for;
   - the review summary, with any finding still open.
3. When CI fails, read why, fix it, and push again. Never skip, delete or weaken a test or a check to get green.
4. Give the engineer the pull request link and the open items.
