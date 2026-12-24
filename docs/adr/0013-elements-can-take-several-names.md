---
status: accepted
---

# An element can take names besides its own

An element has one id, and its parent is part of it: the constraint `app.t.t_pkey`, the index `app.t.i`. PostgreSQL also puts the index of the constraint, and the index itself, among the tables of the schema. `IElementKind.GetOtherNames` gives these names, each with its scope. They are not ids: nothing refers to an element through them, except statements such as `COMMENT ON INDEX app.i`, which find the element whose own name it is (`IsOwnName`).

This amends the contract of [ADR 0006](0006-element-kind-contract-and-vertical-slices.md), as it planned for step 10, along with `ITemplateExpander`, which copies parts of an element for `CREATE TABLE ... (LIKE ...)`.

## Why

The compiler must refuse a table with the name of an index, generated names must avoid them, and a deployment must free a name before it uses it again. With an id in the schema instead, an index would not be a child of its table: it would not go with it, would not follow it when it is renamed, and a report could not show it under its table.

## Consequences

Both members have a default, so the kinds that do not need them do not change. The three users of names, the compiler, the generated names and the planner, all look at `GetOtherNames`: a new one must too.
