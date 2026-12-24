# 07: Live catalog reader

Depends on: 03 · Unblocks: 08 · Size: M

## Goal

Read the structure of a live PostgreSQL 15–19 database into a Model of the same shape the compiler produces, with the dependency edges the planner will need. Deliver the framework and the schema and extension kinds, plus `pgdt extract`.

## Read first

`docs/plan/00-overview.md`, ADR 0001, 0003, 0005, `docs/agents/extension-points.md`, `docs/agents/testing.md`.

## Requirements

**Framework** (`PGDT.Database`). Connect with Npgsql (`NpgsqlDataSource`): connection string, `PG*` environment variables, password from environment or standard-input, SSL modes, timeouts, cancellation. Connection strings are always redacted in logs and errors (C10). Open one `REPEATABLE READ READ ONLY` transaction for the whole read so the Model is a consistent snapshot, and set a statement timeout.

Each element kind provides a catalog reader per PostgreSQL version range, with its SQL as embedded `.sql` resources, and the reader issues a bounded number of queries regardless of the object count. A selection helper picks the right query for the server's `server_version_num`.

**Scope and filters.** Exclude system schemas (`pg_*`, `information_schema`), temporary schemas, and every object that belongs to an extension (`pg_depend` type `e`), while still reading the extension itself with its version and schema. `--schemas` and `--exclude-schemas` narrow the read.

**Dependencies.** Read normal and auto dependency edges (`pg_depend`, including view rewrite rules) and map them to element ids through an `OidMap` (class, object, sub-object to `ElementId`) that each kind fills as it reads. The Model returned carries these edges as its dependency graph; step 09 replaces and extends objects using them.

**Kinds**: schema (name, owner kept as data but not compared until step 15, comment) and extension (name, version, schema, comment). Role names appear only as role references.

**`pgdt extract`**: `pgdt extract --connection <cs> --output <path.pgpac>` writes a Package containing the Model and no scripts. Version-aware: record the server version in the manifest.

Out: tables and other families (10 onward), authentication providers beyond passwords (21), comparison.

## Acceptance criteria

- Testcontainers on 15–19: create schemas, extensions (`pg_trgm`, `citext`) and comments, extract, assert the Model equals the expected one; system and extension-owned objects are absent.
- A test creates and drops objects concurrently with a read and asserts the Model is a consistent snapshot.
- A test with 5,000 schemas finishes within a stated budget and issues a bounded number of queries (assert the count).
- A wrong password error contains no secret.
- `pgdt extract` output is deterministic (same server state, same bytes, apart from the recorded server version).

## Documentation

- `docs/user/guides/connecting.md` (connection strings, environment variables, SSL, the minimal privileges required: connect and read catalogs), `docs/user/reference/cli.md` section for `extract`.
- `docs/agents/database-reader.md`: how to write a catalog reader for a kind, SQL conventions, the `OidMap`, snapshot rules; pointer in `AGENTS.md`; update `architecture.md` and `extension-points.md`.

## Hand-off

Produces: the reader framework, `OidMap`, snapshot semantics, version-aware query selection, schema and extension readers, `pgdt extract`. Every slice adds a reader through this framework.
