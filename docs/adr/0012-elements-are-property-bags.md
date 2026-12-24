---
status: accepted
---

# Elements are bags of described properties

An Element has no class of its own per kind. It is an id, a set of named values, children and a comment. The kind declares each property once, as an `ElementProperty<T>`: its name, how two values compare, and whether its absence means "must be absent" or "not managed". Values belong to a closed set of types: flag, number, text, SQL, reference, list and map.

This changes two defaults of step 03, which asked for elements serialized by System.Text.Json source generation, polymorphic by kind.

## Why

- **Generic code covers every kind.** Comparison, JSON, reports, the schema tree of the IDEs and merging `ALTER ... OWNER TO` into a `CREATE` are written once. With one class per kind, each slice writes them again and can forget a property in one of them.
- **A comparison cannot miss a property.** A property that exists is declared, and a property that is declared is compared.
- **A Package can be read without knowing its kinds**, by a tool or by an older version of PGDT.
- **Slices stay independent.** A polymorphic serializer needs a list of all derived types in one place, which parallel slices would all edit (ADR 0006).

## Considered options

- **One record per kind, source-generated JSON**: typed access everywhere, but the costs above. The typed descriptors give the same safety where a kind reads its own properties: `column.Get(ColumnKind.IsNotNull)` is a `bool`.
- **One record per kind, with reflection for the generic work**: hides the comparison rules in attributes and is slow. Rejected.

## Consequences

- Property names and value types are part of the Package format (rule C6): renaming one means a new format version.
- A property is not stored when it has its default value, so that "absent" and "default" cannot differ.
- Properties can come from somewhere else than the kind: a facet adds an owner or privileges to many kinds, without editing them.
- What is a child and what is top-level follows the plan: columns, constraints, triggers and policies are children, whose id contains the name of their parent; everything named inside a schema is top-level.
- Children are sorted by id, never by position. A position that matters is a property.
