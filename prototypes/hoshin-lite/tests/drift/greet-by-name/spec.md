```jsonc
{ "layout": 2, "title": "Greet by name", "system": "greeter", "date": "2026-12-05", "status": "accepted" }
```

# Spec: Greet by name

## Requirements

```gherkin
Feature: Greet by name

  @R1 @from:outcome-1
  Rule: A user who gives a name is greeted by it

    @R1.1
    Scenario: A plain name
      Given the user gives the name "Ada"
      When the greeter greets them
      Then the greeting is "Hello, Ada"

  @R2 @from:outcome-2 @from:D1 @from:D2
  Rule: A user who gives no usable name gets the default

    @R2.1
    Scenario Outline: No usable name
      Given the user gives the name "<name>"
      When the greeter greets them
      Then the greeting is "Hello, world"

      Examples:
        | name |
        |      |
        | "  " |
```

## Out of scope

Remembering names between visits.

## Open questions

None.

## Areas of concern

None: the change is local to the greeting.
