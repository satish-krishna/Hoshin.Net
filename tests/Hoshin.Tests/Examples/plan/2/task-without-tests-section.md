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

### T1: Quiet task

```jsonc
{ "id": "T1",
  "kind": "no-test", "updates": ["config/app.json"], "repo": "app" }
```

#### Change

Write it.

#### Done when

It passes.
