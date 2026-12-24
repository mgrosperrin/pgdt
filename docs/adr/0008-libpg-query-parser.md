---
status: accepted
---

# Parse SQL with libpg_query through a .NET wrapper

PGDT uses libpg_query, the real PostgreSQL parser extracted as a library, instead of a hand-written or ANTLR grammar. It is called through the `pgsqlparser` NuGet package, version 2.1.0 (libpg_query 18.1.0, the grammar of PostgreSQL 18.6).

Only `PGDT.Parsing` calls the package's functions; everything else goes through `ISqlParser`, and the build enforces it. The node types of the parse tree (`CreateStmt`, `ColumnDef`...) are the package's, and are used everywhere: they are generated from `pg_query.proto`, so another binding to libpg_query can produce the same ones.

## Evidence

Measured in December 2026. A test name is in `tests/PGDT.Parsing.Tests` and can be run again.

| Need | `pgsqlparser` 2.1.0 | `Npgquery` 1.2.0 |
|---|---|---|
| libpg_query | 18.1.0 | 18.1.0 |
| Licence | MIT; libpg_query is BSD-3-Clause | MIT; same |
| Native binaries | Windows, Linux (glibc 2.17 and musl) and macOS, each on x64 and arm64 | No Linux musl, no macOS x64: **not enough** |
| Trimming and Native AOT | Yes: a native Linux executable that parses, deparses and reads PL/pgSQL was built without a warning and ran | Not evaluated |
| Releases | 0.2.0 in October 2025 to 2.1.0 in October 2026, one maintainer | 1.0.0 to 1.2.0, one maintainer |
| Locations on statements and nodes | Yes, UTF-8 bytes, start only (`Node_locations_become_spans_in_the_script`) | Not evaluated |
| Scanner on invalid SQL | Nothing at all is returned after an invalid token; worked around (`An_invalid_token_does_not_hide_the_others`) | Not evaluated |
| Line and column of a syntax error | Yes (`Errors_point_at_the_offending_token`) | Not evaluated |
| PL/pgSQL | Yes, with limits; mostly worked around, the rest is reported as unsupported and never as an error (`PlpgsqlTests`) | Not evaluated |
| Deparse | Yes; some names lose their quotes; worked around (`Deparsed_statements_parse_to_the_same_tree`) | Not evaluated |
| Protobuf messages | Yes, Google.Protobuf | Not evaluated |
| 8 threads, 1,000 scripts each | Same results as one thread (`Parallel_results_equal_sequential_ones`) | Not evaluated |
| Speed, 10,000 statements | 0.23 s on one thread, 0.08 s on 4 cores (`tests/PGDT.Benchmarks`) | Not evaluated |

`Npgquery` was ruled out on its native binaries, so its other capabilities were not tested.

Syntax by version, checked on a corpus against the servers themselves (`The_server_accepts_what_the_folders_say`): the grammar accepts all the statements for PostgreSQL 15 to 18. Syntax that is new in 19 gives an ordinary syntax error, never a crash. This covers `IGNORE NULLS`, `ON CONFLICT DO SELECT`, `FOR ALL SEQUENCES`, `FOR ALL TABLES EXCEPT`, `CREATE SUBSCRIPTION ... SERVER`, `REPACK` and `WAIT FOR LSN`. libpg_query has no branch for PostgreSQL 19 yet.

## Considered options

- **`Npgquery`**: see the table.
- **Own P/Invoke binding to libpg_query**: the fallback if `pgsqlparser` is abandoned. It adds a native build for eight platforms to CI.
- **ANTLR grammar**: managed only, but less exact and slower; last resort.

## Consequences

- Whatever loads the parser ships one native library per platform, about 3 to 4 MB each ([parsing.md](../agents/parsing.md)).
- One grammar serves all versions. PGDT accepts syntax that is too recent for the target version unless a check says otherwise, and refuses syntax that is new in 19 (ADR 0005).
