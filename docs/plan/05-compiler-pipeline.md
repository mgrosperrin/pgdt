# 05: Compiler pipeline

Depends on: 03 and the `ICatalog` interface from step 04's first PR (the packs themselves can land later; develop against the interface and a fake from the test kit) · Unblocks: 06, 08, 22 · Size: L

## Goal

Turn a list of definition scripts and project options into a validated Model plus Diagnostics, as a library (`PGDT.Compilation`) and as the `pgdt compile` command in a new `PGDT.Cli` project. Prove it with the first real element kinds: **schemas** and **extensions**.

## Read first

`docs/plan/00-overview.md`, ADR 0001, 0006, 0007, 0009, 0010, `docs/agents/extension-points.md`, `docs/agents/parsing.md`, `docs/agents/catalog-packs.md`, `docs/agents/localization.md`.

## Requirements

**Phases**, each a separate, testable unit: load (UTF-8 with or without BOM) → parse → classify and bind (kinds turn statements into elements; the few supplementary statements the CREATE-strict rule allows, such as `COMMENT ON` and `GRANT`, merge into the element they target, in any order) → expand (implicit elements) → resolve references (through `ICatalog`) → validate (kind validators and cross-cutting rules) → order (dependency graph) → result.

**Incremental by design.** `PGDT.Compilation` exposes an immutable `ProjectCompilation` with `WithChangedFile(path, text)`, `WithRemovedFile`, `WithAddedFile`; unchanged files are not reparsed, only affected dependents are re-resolved, results are thread-safe and cancellable. The language server (step 22) depends on this; retrofitting it later is costly, so build it now. A property test shows an incremental result equals a full recompute for random edit sequences.

**Cross-cutting rules** (each a Diagnostic with a code, a doc page and a Message in the neutral catalog, advice included): duplicate definition of an element; identifier over 63 bytes; statements not allowed in a definition script, each with its own message and advice: data statements (`INSERT`, `UPDATE`, `DELETE`, `COPY`, `SELECT`), `DO` blocks, psql meta-commands, `CREATE TABLE ... AS`, `SELECT INTO`, temporary objects, `CREATE DATABASE`, `CREATE ROLE`, `CREATE TABLESPACE`, transaction control, and `SET search_path` (use qualified names or the project `SearchPath`); other session `SET` statements are warnings and ignored.

**The CREATE-strict rule** (ADR 0009). A definition script describes the final state as if building an empty database, so it contains `CREATE` statements plus only: `COMMENT ON`, `GRANT` and `REVOKE`, `ALTER DEFAULT PRIVILEGES`, `ALTER ... OWNER TO`, and the `ALTER` forms an element kind explicitly lists because its `CREATE` cannot express them (for example enabling row-level security, replica identity, a trigger's enabled state). Everything else is rejected with a Diagnostic that names the `CREATE` form to use: every `DROP`; every `RENAME` (point to the refactorlog); `ALTER TABLE` adding, dropping or altering columns or constraints (declare them in the `CREATE TABLE`, which is always possible because file and statement order never matter); `ALTER SEQUENCE`, `ALTER TYPE`, `ALTER VIEW`, `ALTER FUNCTION`, `ALTER EXTENSION` and `ALTER ... SET SCHEMA`. Each kind's step lists its accepted `ALTER` forms; this step enforces the generic rule and the list mechanism. Any statement of a kind not yet implemented is an error naming the kind, never silently skipped (the never-ignore-silently rule). Syntax errors carry line and column.

**Name resolution** follows PostgreSQL semantics with the project's search path (default `public`; `pg_catalog` is always searched first); unqualified creation goes to the first schema of the search path.

**Schema kind**: `CREATE SCHEMA [IF NOT EXISTS] name [AUTHORIZATION role]`, `COMMENT ON SCHEMA`. **Extension kind**: `CREATE EXTENSION [IF NOT EXISTS] name [WITH SCHEMA s] [VERSION v] [CASCADE]`; an extension whose pack is not referenced is an error with the exact way to reference or generate one; objects owned by an extension come from its pack and are external. Both implement the full contract, including their documentation pages, except catalog reading and scripting, which steps 07 and 09 add through the same kinds.

**`pgdt compile`**: `pgdt compile --manifest <path>` reads the build manifest (list of items, properties, references with their kind, path and mode, output path; its schema is defined here and consumed by step 06), writes diagnostics to stderr in MSBuild canonical format, and (until step 06 supplies the package writer) writes the Model JSON. Add `--diagnostics-format text|json` (SARIF arrives in step 21) and `--locale <tag>` (also `PGDT_UI_LANGUAGE`; default English, decision P11; step 21 makes it global): Diagnostics carry Messages through the pipeline and are rendered for that culture only at the output boundary, so the Model and the exit code never depend on it. Exit codes follow the numbering frozen in step 21: 0 success, 1 build errors, 4 tool failure (2 and 3 are reserved for differences found and blocked data loss).

Out: the package format and SDK (06), catalog reading (07), tables and everything else (10 onward).

## Acceptance criteria

- Schemas and extensions compile, merge supplementary statements in any file order, and permuting file order or statement order yields an identical Model.
- Every cross-cutting rule has a failing-input test and its Diagnostic page.
- Oracle tests on PostgreSQL 15–19: for each negative case (duplicate schema, unknown extension version, `SET search_path`, `CREATE TABLE AS`) PostgreSQL or the documented policy agrees; no false errors on a corpus of valid scripts.
- Incremental equals full recompute (property test).
- `pgdt compile` works from the command line on a sample manifest; diagnostics appear in `file(line,col): error PGDT####: message` form.
- `pgdt compile --locale qps-ploc` renders every Diagnostic of this step through the pseudo-locale with its arguments intact, and the Model and exit code equal those of the English run.

## Documentation

- `docs/user/guides/writing-definition-scripts.md` (what a definition script may contain, ordering independence, search path rules, what is rejected and why).
- `docs/user/objects/schemas-extensions.md`, one `docs/user/diagnostics/PGDT####.md` per new code.
- `docs/agents/compiler.md` (phases, incremental design, how a kind plugs into binding), updates to `architecture.md` and `extension-points.md`; pointer in `AGENTS.md`.
- `GLOSSARY.md`: confirm **Definition script**, **Diagnostic**.

## Hand-off

Produces: `ProjectCompilation` and its incremental API, the build manifest schema, the cross-cutting diagnostics, the schema and extension kinds, `PGDT.Cli` with `compile`. Step 06 packages the result; step 22 hosts the incremental API.
