---
status: accepted
---

# Support PostgreSQL 15 to 19

PGDT targets PostgreSQL 15, 16, 17, 18 and 19 for parsing, catalog reading, script generation and CI. PostgreSQL 14 reached end of life in November 2026 and is not supported. PostgreSQL 19 was released on 19 November 2026; until libpg_query ships a PostgreSQL 19 grammar, definition scripts are parsed with the PostgreSQL 18 grammar, and syntax that only exists in 19 produces a clear "unsupported syntax" Diagnostic instead of a crash.

## Consequences

Every element kind must read the catalog correctly on all five versions (version-aware queries) and run its convergence tests on all five in CI. Behaviour that differs between versions (for example how `NOT NULL` constraints are stored from 18) is handled inside the element kind, never by the caller.
