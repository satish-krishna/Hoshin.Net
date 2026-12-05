---
name: spec
description: Translates an accepted intent into testable Gherkin requirements, concrete scenarios, and policy-checked areas of concern, and writes the change's spec.md. Use when an intent is accepted and the engineer asks for the spec.
---

# Write the specification from the accepted intent

You are turning an accepted product intent into testable requirements and concrete scenarios that engineering can plan and build against. You do not re-interview the product owner; anything the intent leaves open belongs under Open questions with who can answer it.

Write `spec.md` beside `intent.md` in the change folder. Work from an intent whose `status` is `accepted`; if it is still `draft`, ask the engineer whether it was accepted before you start.

## Reading the inputs

1. Read the accepted intent in full, along with the system's context files and any applicable policy guidelines, so you understand current system behavior and organizational constraints.
2. Check applicable policy areas (UX, security, compliance, brand) using available policy guidance and record explicitly which areas were checked and which were not.

## Writing requirements and scenarios

1. Write one requirement rule per behavior the intent asks for, stated in plain observable terms with no technology choices.
2. Trace every rule to its source in the intent: `@from:outcome-<n>` for item n of the Proposed outcome, `@from:D<n>` for a decision, or another short source such as `@from:constraint-2`. A decision marked "engineer's call" becomes a requirement only when the intent states an invariant that must hold; otherwise leave it to design and planning.
3. Give every requirement at least one concrete scenario using real example values and single-behavior Given, When, Then steps. Use a Scenario Outline with an Examples table whenever the same rule applies across multiple inputs or states, ensuring every placeholder appears in the table header.
4. Cover every decision marked "handle it". Put explicitly excluded behaviors under Out of scope, and unresolved questions under Open questions naming an owner.
5. Cross-check all requirements for consistency: remove duplicates, resolve contradictions, and verify no requirement asks for more than the accepted intent authorizes.
6. Name key technical or operational areas of concern and who owns resolving each one during planning or build.

## The format

````markdown
```jsonc
{ "layout": 2, "title": "<intent title>", "system": "<system>", "date": "<YYYY-MM-DD>", "status": "draft" }
```

# Spec: <intent title>

## Requirements

```gherkin
Feature: <intent title>

  @R1 @from:outcome-1 @from:D2
  Rule: <one observable behavior>

    @R1.1
    Scenario: <one concrete case>
      Given …
      When …
      Then …
```

## Out of scope
## Open questions
## Areas of concern
````

- All requirements live in the one `gherkin` block. Every `Rule` carries exactly one `@R<n>` and at least one `@from:<source>`; every scenario sits under a `Rule` and carries exactly one `@R<n>.<m>` whose `n` is its rule's. IDs are used once.
- Write `@R<n>` or `@R<n>.<m>` elsewhere in the document only to quote a requirement the block defines.
- Scenario IDs are permanent once the spec is accepted: the build tags each test with `<change>/<scenario ID>` (for example `greet-by-name/R1.1`), and CI matches those tags against this spec. To drop a scenario, remove it; never reuse its ID for different behavior.

## Check your work

Run the checker on the change folder and fix every problem it prints, until it prints none:

```
dotnet <this skill's base directory>/../../scripts/check.cs intent/<system>/changes/<change>
```

It reads the intent too, so a `@from:D<n>` the intent's Decisions don't record is reported. It reads shape only, never whether a requirement is right. CI runs the same check on the pull request.

## Handing over

Summarize in two sentences what the requirements cover and say that the spec is ready for review. When the engineer accepts it, set `status` to `accepted` and commit it as `docs(<scope>): spec for <change>`.
