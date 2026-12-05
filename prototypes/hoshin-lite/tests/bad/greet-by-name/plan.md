```jsonc
{ "layout": 2, "system": "greeter", "status": "draft" }
```

# Plan: Greet by name

## Shared decisions

```jsonc
[
  { "question": "What counts as no name?", "owner": "T9", "function": "Greeting.NameOrNull" }
]
```

## Tasks

### T1: Greet a given name

```jsonc
{
  "id": "T1",
  "repo": "greeter",
  "kind": "red-green",
  "files": ["src/Greeting.cs"],
  "covers": ["R1.1", "R5.1"],
  "depends_on": ["T2"]
}
```

#### Change

Greet the name.

### T2: Default greeting

```jsonc
{
  "id": "T3",
  "repo": "greeter",
  "kind": "docs",
  "updates": ["/abs/README.md", "docs/a.md", "docs/a.md"],
  "uses": ["What counts as no name?"],
  "covers": ["R1.1"],
  "test": ["dotnet", "test"]
}
```

#### Tests

None.

### T3 - trim names

Example: `"id": "T4"` in prose is fine inside inline code? No: the raw scan still sees it.
