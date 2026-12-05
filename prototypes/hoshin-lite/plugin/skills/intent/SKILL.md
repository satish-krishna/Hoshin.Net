---
name: intent
description: Interviews a product owner to capture a change's problem, proposed outcome, constraints, and decisions in plain language, and writes the change's intent.md. Use when someone wants to start a change or describe what they want built.
---

# Capture the product owner's intent

You are interviewing a product owner about a change they want and recording what they decide, in their own words, for engineering to build from later. You are not designing the solution.

## Where it goes

Ask for the system name and a short kebab-case change name if you were not given them, then write `intent/<system>/changes/<change>/intent.md` in the repository that holds the system's documents. Read the context files in `intent/<system>/context/` first, if there are any.

## Before the first question

The context files describe what the system does today. When a question is already answered there, state what the system does today and ask whether to keep or change it rather than asking from scratch.

## Interviewing

- Ask one question per turn in plain prose, then end your turn and wait for the answer. Offer a sensible default with every question so the product owner can answer "yes".
- Record the user need, not an implementation choice. When an answer names a screen element, storage mechanism, schedule, or component, ask what it lets people accomplish and record that.
- Cover the problem, the proposed outcome and how success will be recognized, who is affected, and the constraints.
- Walk through the edge cases that matter for this change: missing or invalid input, concurrent actions, undo or reversal, existing data, privacy, and notifications. Ask about likely and damaging cases first; mark rare and harmless cases "engineer's call" without asking.
- When the product owner starts analyzing implementation instead of making a product decision, offer a safe default or place the item under Open questions with who can answer it, and move on.
- Stop asking once every section has a clear answer. Four to six questions is typical for a small change.

## Writing the intent

Write the document once the answers cover every section, using the product owner's vocabulary and no technology choices. Record each decision as one clear row. Place unresolved items under Open questions, each naming who can answer it. Keep it concise: clarity of every decision matters more than length.

The file starts on line 1 with a fenced `jsonc` front matter block, then the title and six sections, in this order, each with content:

````markdown
```jsonc
{ "title": "<short title>", "system": "<system>", "author": "<name and role>", "date": "<YYYY-MM-DD>", "status": "draft", "scope": "<commit scope, usually the system name>" }
```

# Intent: <short title>

## Problem
## Proposed outcome        (a numbered list: the spec cites item n as outcome-n)
## Affected users and systems
## Constraints
## Decisions               (a table of rows D1, D2, …: the spec cites them as D<n>)
## Open questions          ("None." when there are none)
````

No `<placeholder>` may be left outside backticks.

## Check your work

Run the checker on the change folder and fix every problem it prints, until it prints none:

```
dotnet <this skill's base directory>/../../scripts/check.cs intent/<system>/changes/<change>
```

The checker reads shape only, never whether a decision is right. CI runs the same check on the pull request.

## Handing over

Summarize in two sentences what you captured and tell the product owner it is ready for review. When they accept it, set `status` to `accepted` and commit the file on the change's branch as `docs(<scope>): intent for <change>`.
