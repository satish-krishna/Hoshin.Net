```jsonc
{ "layout": 2, "system": "greeter", "date": "2026-12-05", "status": "draft" }
```

# Plan: Greet by name

## Shared decisions

```jsonc
[
  { "question": "What counts as no name?", "owner": "T1", "function": "Greeting.NameOrNull" }
]
```

## Tasks

### T1: Greet a given name

```jsonc
{
  "id": "T1",
  "repo": "greeter",
  "kind": "red-green",
  "updates": ["src/Greeting.cs"],
  "creates": ["tests/GreetingNameTests.cs"],
  "covers": ["R1.1"],
  "test": ["dotnet", "test", "tests/Greeter.Tests.csproj", "--filter", "FullyQualifiedName~GreetingNameTests"]
}
```

#### Change

`Greeting.For(string? name)` returns `Hello, <name>` when `Greeting.NameOrNull` gives a name.

#### Tests

`GreetingNameTests.GreetsAda` fails today because the greeting ignores the name.

### T2: Keep the default for no usable name

```jsonc
{
  "id": "T2",
  "repo": "greeter",
  "kind": "red-green",
  "depends_on": ["T1"],
  "uses": ["What counts as no name?"],
  "updates": ["src/Greeting.cs"],
  "creates": ["tests/GreetingDefaultTests.cs"],
  "covers": ["R2"],
  "test": ["dotnet", "test", "tests/Greeter.Tests.csproj", "--filter", "FullyQualifiedName~GreetingDefaultTests"]
}
```

#### Change

Whitespace-only names go through `Greeting.NameOrNull` and fall back to the default.

#### Tests

`GreetingDefaultTests` with an empty name and a name of two spaces; the second fails after T1.
