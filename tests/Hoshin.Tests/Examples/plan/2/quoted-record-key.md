```jsonc
{ "layout": 2,
  "system": "demo" }
```

# Plan: New shape

## Shared decisions

```jsonc
[{ "question": "How a problem is reported",
  "owner": "T1",
  "function": "formatProblem(p)" }]
```

## Tasks

### T1: First task

```jsonc
{ "id": "T1",
  "kind": "no-test", "repo": "app",
  "depends_on": [],
  "updates": ["src/a.ts"],
  "covers": ["R1.1"] }
```

#### Change

Write it.

Quote a record the way a document about this format does:

````md
### T9: Example

```jsonc
{ "id": "T9",
  "kind": "no-test", "updates": ["config/app.json"], "repo": "app" }
```
````

#### Tests

Test it first.

#### Done when

It passes.

### T2: Second task

```jsonc
{ "id": "T2",
  "kind": "no-test", "updates": ["config/app.json"], "repo": "app",
  "depends_on": ["T1"],
  "uses": ["How a problem is reported"],
  "supports": ["R1.1"] }
```

#### Change

Use it.

#### Tests

Test it too.

#### Done when

It passes.
