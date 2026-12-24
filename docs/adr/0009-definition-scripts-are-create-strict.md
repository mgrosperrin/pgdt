---
status: accepted
---

# Definition scripts are CREATE-strict

A definition script describes the final state as if building an empty database: `CREATE` statements, plus `COMMENT ON`, `GRANT`/`REVOKE`, `ALTER DEFAULT PRIVILEGES`, `ALTER ... OWNER TO`, and the few `ALTER` forms whose property a `CREATE` cannot express (row-level security enablement, replica identity, trigger enabled state). Constraints, columns, sequence ownership, enum labels and the like are declared inside the `CREATE` statement. `DROP`, `RENAME` and every other `ALTER` are rejected with a Diagnostic that points to the `CREATE` form or the refactorlog.

## Considered options

- **Accept any `ALTER` that describes a final state** (the SQL Server Data Tools habit, for example `ALTER TABLE ... ADD CONSTRAINT` in a separate file): more flexible when importing existing scripts, but one object can then be defined in several places and in several ways, which makes scripts harder to read and the Model harder to explain. Rejected by the owner.

## Consequences

Because file and statement order never matter, inline definitions are always possible, even for tables that reference each other. Import (step 19) always writes constraints inline. A user migrating hand-written migration scripts has to restate them as final-state `CREATE` statements; the Diagnostics say how.
