# 12: Types and domains

Depends on: 10 · Unblocks: 14 · Size: M

## Goal

Build, compare, script and publish **user-defined types**: enums, composite types, range types, and domains.

## Read first

`docs/plan/00-slice-checklist.md`, `docs/agents/element-kinds/table.md`, `docs/agents/deployment.md`.

## Scope

- **Enum**: `CREATE TYPE ... AS ENUM`. Adding a value uses `ALTER TYPE ... ADD VALUE ... BEFORE|AFTER` and the new value is unusable until the transaction commits: flag `NonTransactional` and order accordingly, and warn when the same plan also uses the new value. Removing or reordering labels is impossible in place: report a Diagnostic and, only on explicit option, replace the type (which may be data loss when columns use it). Renaming a label is a rename (step 18 hook).
- **Composite**: attributes with types and collations; `ALTER TYPE ADD|DROP|ALTER ATTRIBUTE` with the cascade behaviour PostgreSQL enforces when columns use the type.
- **Range**: subtype, subtype operator class, collation, canonical and subtype-diff functions, and the multirange type name; both array and multirange types are implicit elements.
- **Domain**: base type, default, `NOT NULL`, named `CHECK` constraints, collation. Per ADR 0009, `ALTER TYPE` and `ALTER DOMAIN` are never source statements (enum labels, attributes and domain constraints are declared in the `CREATE`); the planner uses them as deployment operations.
- Base types and shell types (C language) are rejected with a Diagnostic.
- Implicit array types (`_name`) resolve as types everywhere.
- The catalog reader must recognize and skip the implicit row types of tables and the array types of elements it already read.
- Updates the resolution of column types in step 10: a column whose type is now defined resolves, and changing a type used by columns drives the planner's replace-with-dependents path.

Out: base types, operators and casts (17), privileges (15).

## Acceptance

The slice checklist, plus: tests adding an enum value inside a publish that also uses it (expect the documented behaviour), a composite attribute change on a type used by a table column, a domain with a check changed while a column uses it, and mutation convergence for each property.

## Documentation

`docs/user/objects/types.md`, the checklist docs, `docs/agents/element-kinds/type.md`.

## Hand-off

Produces: type kinds, implicit array and multirange elements, enum non-transactional ordering.
