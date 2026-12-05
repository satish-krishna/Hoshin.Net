```jsonc
{ "title": "Greet by name", "system": "greeter", "status": "draft" }
```

# Spec: Greet by name

## Requirements

```gherkin
Feature: Greet by name

  @R1
  Rule: A user who gives a name is greeted by it

    @R1.1
    Scenario: A plain name
      Given the user gives the name "Ada"
      Then the greeting is "Hello, Ada"

    @R2.2
    Scenario: A name with spaces
      Given the user gives the name "Ada Lovelace"
      Then the greeting is "Hello, Ada Lovelace"

  @R2 @from:D7
  Rule: A user who gives no usable name gets the default

    @R2.1
    Scenario Outline: No usable name
      Given the user gives the name "<name>"
      Then the greeting is "<greeting>"

      Examples:
        | name |
        |      |

  @R3 @from:outcome-1
  Rule: Names are trimmed
```

@R4.1 is added later.
