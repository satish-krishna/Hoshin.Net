# hoshin-lite: the skills without the guards

An experiment, not part of Hoshin.Net's product. Hoshin assumes an agent can't be trusted, so a driver walks each change through a state machine, guards every edit, and verifies red and green itself. hoshin-lite flips that.

**The premise:** with the right context, intent and spec, a current model builds the change without being steered step by step. CI catches the drift, the same way this repository's own development trusts CI rather than a guard.

What CI can see is the limit of that premise. Build and tests catch regressions, but not drift from the spec, because CI doesn't know the spec exists. So hoshin-lite keeps one check that Hoshin never needed: every scenario of the spec is named by a test, and no test names a scenario the spec doesn't have.

Nothing under `src/` or `skills/` was changed. The prototype is not in `Hoshin.sln` and not built by this repository's CI.

## What is in the plugin

| Skill | What it does | Taken from |
|---|---|---|
| `context` | Writes what a system does today, in business language, with provenance | `skills/context` as it is |
| `intent` | Interviews the product owner and writes `intent.md` | `skills/intent`, plus the format the driver used to hand over |
| `spec` | Turns an accepted intent into Gherkin requirements in `spec.md` | `skills/spec`, plus the format and the test-tag rule |
| `build` | The workflow from accepted spec to pull request: branch, test first, tag each test with its scenario, check, review, pull request | New. Replaces the driver, `plan`, `implement` and the eight outcome-relay skills |
| `review` | An independent review against the intent, the spec and every written guideline in the repository | `skills/review`, plus finding and reading all of the repository's guidelines |

The procedures were taken from Hoshin.Net at `1ea0e97`.

Left out:
- `plan`: no plan step is the point of the experiment;
- `fix`, `implement` and `setup`;
- the skills that only relay the driver's outcomes: `accept`, `decline`, `reopen`, `retry`, `override`, `abandon`, `done`;
- the old `build`.

The plugin has no hooks. Acceptance is the `status` field of a document, set when a person accepts it.

## The checker

`plugin/scripts/check.cs` is a .NET 10 file-based program. Its only package is `Gherkin`, the same one `Hoshin.Workflow` uses. The first run builds it (about 10 s); later runs take about 0.3 s.

```
dotnet plugin/scripts/check.cs <change folder> [--tests <dir>]... [--root <dir> | --root <repo>=<dir>]...
```

- **Always:** the shape of `intent.md` and `spec.md`, with the same rules as Hoshin's `IntentReader` and `SpecReader`:
  - front matter, sections and their order, leftover placeholders;
  - Gherkin tags, IDs, outline parameters, stray tags.
- **Beyond Hoshin:**
  - every `Rule` has a `@from:` tag;
  - a `@from:D<n>` must name a decision the intent records.
- **`--tests <dir>`:** the spec-to-test link.
  - It scans the test files under `<dir>` for `<change>/<scenario ID>`, for example `greet-by-name/R1.1`, where `<change>` is the change folder's name, so IDs of different changes never collide.
  - Test files are files in `test`, `tests`, `__tests__` or `*.Tests` folders, and files named `*Tests.cs`, `*.spec.ts`, `*.test.*`, `*_test.*` or `*.feature`.
  - `bin`, `obj`, `node_modules`, `dist` and `.git` are skipped.
  - It reports a scenario no test names, a tag naming a scenario the spec lacks, and a tag naming a whole requirement instead of a scenario.
- **`plan.md`, optional:** if a change folder has one, it is checked with the rules of `PlanReader` and `CrossChecker`: task records, kinds, paths, dependencies, shared decisions, and coverage of each scenario by exactly one task. With `--root`, the task paths are also checked against the checkout. This lets a later variant of the experiment bring the plan back.

It prints one `<file>:<line>: <message>` per problem. The exit code is 0 for none, 1 for problems, and 2 for a usage error. It blocks nothing; the agent runs it on its own work, and CI runs it on the pull request.

The documents keep Hoshin's layout-2 formats and its folder layout (`intent/<system>/changes/<change>/`), so a change written with hoshin-lite can later be read by full Hoshin.

## Install

From a checkout of this repository, in Claude Code:

```
/plugin marketplace add <path to Hoshin.Net>/prototypes/hoshin-lite
/plugin install hoshin-lite@hoshin-lite
```

For a one-off session, use `claude --plugin-dir <path to Hoshin.Net>/prototypes/hoshin-lite/plugin` instead. The skills are `/hoshin-lite:context`, `/hoshin-lite:intent`, `/hoshin-lite:spec`, `/hoshin-lite:build` and `/hoshin-lite:review`. The machine needs the .NET 10 SDK.

To have CI catch drift in a repository that uses the plugin:
1. Copy `plugin/scripts/check.cs` and `plugin/scripts/Directory.Build.props` to `.github/hoshin-lite/`.
2. Copy `plugin/ci/hoshin-lite.yml` to `.github/workflows/`.

The workflow checks every change folder the pull request touches. When the pull request also changes code, it checks the spec-to-test link as well, so a pull request with only the intent and spec doesn't fail for having no tests yet.

## Running the experiment

1. Pick changes small enough to finish in a session or two, in a repository with real CI. Run some through full Hoshin and some through hoshin-lite, or the same change through both.
2. Per change, record:
   - **Defects at the pull request:** CI failures on the first push; review findings by severity; problems found after merge.
   - **Spec drift:** scenarios untested or wrongly tested; behavior the intent never asked for. Both are taken from the review and the checker.
   - **Process:** whether tests were seen to fail first. It can't be checked afterwards, so ask the agent and read the commits.
   - **Cost:** wall time, tokens, and human interventions after the spec was accepted.
   - **Engineering decisions:** what the agent decided that the spec left open (the build skill lists these in the pull request), and whether you agree with each.
3. The premise holds if hoshin-lite's pull requests reach a similar defect and drift rate at lower cost. If they don't, the records show which part of the guidance was earning its keep. Plan, Red verification and per-task scope are the likely candidates to bring back, one at a time.

## Tests

```
dotnet tests/run-tests.cs           # compare each case with its expected.txt
dotnet tests/run-tests.cs --update  # rewrite the expectations after a deliberate change
```

| Case | What it shows |
|---|---|
| `good` | An intent and spec with tagged xUnit tests read clean. Production code and build output are not scanned. |
| `drift` | Angular `*.spec.ts` tests that drifted: a scenario no test names, a test naming a scenario the spec lacks, a test naming a whole requirement. Another change's tags are ignored. |
| `bad` | 30 shape problems across intent, spec and plan. |
| `with-plan` | The optional plan mode, including the path checks against a checkout. |
