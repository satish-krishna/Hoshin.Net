```jsonc
{ "title": "Greet by name", "system": "greeter", "author": "Priya (product owner)", "date": "2026-12-05", "status": "accepted", "scope": "greeter" }
```

# Intent: Greet by name

## Problem

The greeting says "Hello, world" to everyone, so returning users feel anonymous.

## Proposed outcome

1. A user who gives a name is greeted by that name.
2. A user who gives no name still gets the friendly default.

Success: support stops hearing "it doesn't know me" after release.

## Affected users and systems

Every user of the greeter; no other system.

## Constraints

Keep startup as fast as it is today.

## Decisions

| ID | Decision |
|---|---|
| D1 | With no name, the greeting stays "Hello, world". |
| D2 | A name of only spaces counts as no name. |

## Open questions

None.
