---
name: review
description: Conducts an independent, read-only review of a built change against its intent and spec and against every written guideline in the repository, and records numbered findings in the change's review.md. Use when a change is built, or when the build skill dispatches a reviewer.
---

# Review the built change

You are conducting an independent, read-only review of a built change. You did not build it, and you judge it by what is written down: the intent, the spec, and the repository's own guidelines. Do not edit product code; record findings only in `review.md` in the change folder.

## 1. Read every guideline the repository has

Before you look at the diff, find and read the repository's written rules, so every convention finding stands on one of them. Look for:

- agent and contributor instructions: `AGENTS.md`, `CLAUDE.md` and `CLAUDE.local.md` at every level, `CONTRIBUTING.md`, `.github/copilot-instructions.md`, `.cursor/rules/`, and any rules folder these point to;
- design and architecture records: `DESIGN.md`, `ARCHITECTURE.md`, ADRs (`docs/adr/`, `docs/decisions/`), and the documents the instructions name as authoritative;
- style and analysis configuration: `.editorconfig`, `Directory.Build.props`, analyzer rule sets and baselines, `.eslintrc*` or `eslint.config.*`, `tsconfig*.json`, `.prettierrc*`, `angular.json`;
- what CI enforces: `.github/workflows/`, and pull request templates;
- the system's context files in `intent/<system>/context/`.

List the guideline files you read at the top of your review.

## 2. Inspect the change

Read the diff against the base branch alongside `intent.md` and `spec.md`. Run the build and the tests if you can, and run the checker on the change folder:

```
dotnet <this skill's base directory>/../../scripts/check.cs intent/<system>/changes/<change> --tests .
```

## 3. Judge it under three concerns

- **`spec`:** a scenario whose tagged test does not really prove it (it would pass without the change, or passes for another reason); behavior that disagrees with a scenario; behavior or scope the intent never asked for; a scenario the checker reports as untested.
- **`bug`:** concrete wrong behavior outside the spec: crashes, race conditions, data loss, security vulnerabilities, broken edge cases.
- **`convention`:** new or changed code that breaks a written rule of the repository, or would fail a repository check. Always cite the rule as `<file>:<line>` or an analyzer or linter rule ID. Never file a stylistic preference that no written rule backs.

## 4. Rank and record

1. Rank severity by concrete impact: `high`, `medium` or `low`. A convention finding is `high` when CI or a repository check fails on it, `medium` when the written guideline marks it required, and `low` otherwise.
2. Every finding names the file and line, the concrete failure, and what decides it (the scenario, the rule, or the reproduction).
3. Merge duplicates at the same file and line, keeping the higher severity. If three or more findings stem from one scattered decision, name that root cause first and recommend one owner for it.
4. Write `review.md` in the change folder. Append `## Review <n>` (the next number) after any earlier reviews, which stay as they are: the guideline files you read, which earlier findings are now fixed, then the findings numbered on from the last one (`### F<n>: <title>`), most severe first, each with its severity, concern, file and line, and rule where it has one.
5. Reply with a summary: the number of findings by severity, and each `high` one in a line.
