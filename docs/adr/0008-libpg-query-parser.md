---
status: proposed
---

# Parse SQL with libpg_query through a .NET wrapper

PGDT uses libpg_query, the real PostgreSQL parser extracted as a library, instead of a hand-written or ANTLR grammar. The candidate wrapper is the `pgsqlparser` NuGet package (libpg_query 18.1, .NET 8 to 10, AOT-compatible, deparse included). Step 02 verifies licence, node locations, PL/pgSQL access, concurrency and PostgreSQL 15–19 syntax coverage, then marks this ADR accepted, or supersedes it with the fallback it selects.

## Considered options

- **Own P/Invoke binding to libpg_query**: fallback if the wrapper lacks locations or PL/pgSQL access; adds a native build to CI.
- **`Npgquery`**: alternative wrapper.
- **ANTLR grammar**: managed only, but less exact and slower; last resort.
