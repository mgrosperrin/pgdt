# 19: Import and update-project

Depends on: 14 (and every kind landed so far) · Unblocks: 25, 28 · Size: L

## Goal

Create a Database project from an existing database (`pgdt import`), and bring an existing project in line with a database (`pgdt update-project`), which powers the "update project" direction of schema compare in the IDEs.

## Read first

`docs/plan/00-overview.md`, `docs/agents/database-reader.md`, `docs/agents/deployment.md` (the create-script generation of each kind), `docs/agents/compiler.md`.

## Requirements

Both commands follow the CLI contract of step 21 (names, options, exit codes, JSON shapes, schema files).

**`pgdt import`**: `pgdt import --connection <cs> --output-directory <dir> [--name <project>] [--layout <name>]` writes `<name>.pgproj`, definition scripts, and a `RoleReference` item for every role named by owners and grants. Default layout `by-schema-kind`: `<schema>/<Kind folder>/<element>.sql`, one element per file; indexes, constraints, triggers, policies and grants live in the file of their table by default (`--layout` selects alternatives). Script text comes from the kinds' create-script generation (step 09 onward) and must be deterministic; function bodies are written verbatim. Generated scripts obey the CREATE-strict rule (ADR 0009): constraints, including foreign keys, are written inline in the `CREATE TABLE` even when tables reference each other. Unsupported or unmodelable parts found in the database (a family step 17 did not cover, base types, invalid indexes) are listed in an `import-report.md` and as Diagnostics; they are never silently dropped. The import report and the console summary are user-facing text (Messages rendered for the requested culture); the generated scripts are English and culture-independent.

**Gate**: `import`, then `compile`, then `compare` the project with the same database must yield zero Differences on the whole convergence corpus. Run this as a standing test.

**`pgdt update-project`**: applies selected Differences (by id, from `pgdt compare --output json`, with the database as Source and the project as Target) to the definition scripts: created elements become new files, modified elements have only their own statements replaced (located through the elements' origin spans; comments and other elements in the same file are preserved), dropped elements remove their statements (and empty files, after confirmation unless `--yes`). It refuses to touch a file with syntax errors, produces a summary of every file changed, and re-compiles at the end; if the result does not compile, it restores the original files.

Out: the IDE UIs (25, 28).

## Acceptance

- The import gate above on at least 10 corpus databases across PostgreSQL 15–19.
- `update-project` tests: add, change and drop each major kind in a multi-element file; comments preserved; failure restores files; deterministic output.
- Import of a database containing an unsupported family reports it and still produces a compiling project.

## Documentation

`docs/user/guides/importing.md` (both commands, layouts, what is reported), `docs/user/reference/cli.md` sections for `import` and `update-project`, `docs/agents/` note in `database-reader.md` or a new `import.md`, README feature table.

## Hand-off

Produces: `import`, `update-project`, the layout system and the by-id selection contract used by the IDE compare UIs.
