# 04: Catalog packs

Depends on: 03 · Unblocks: 05 (soft), 10 and every analysis · Size: L

## Goal

Let the compiler validate references to PostgreSQL's built-in objects and to extension objects without any database. A catalog pack describes what exists in one PostgreSQL major version or one extension; a generator builds packs from real servers; a resolution API serves the analyzer.

## Read first

`docs/plan/00-overview.md`, ADR 0001 and 0005, `docs/agents/extension-points.md`, `docs/agents/testing.md`.

## Requirements

**Pack content, one per PostgreSQL major (15–19).** Everything a user's SQL can legitimately mention in `pg_catalog` and `information_schema`: types (including array, range, multirange and pseudo-types, aliases such as `int4`/`integer`, category, base and element type), functions and procedures with every overload (argument types, modes, names, default count, variadic, return type and whether it returns a set or a table, kind, volatility, strictness, parallel safety), aggregates, operators (left, right, result types), casts (source, target, context: implicit, assignment, explicit), relations of the system catalogs and information schema views *with their columns and types* (so `pg_class.relname` resolves), collations, access methods, operator classes and families, languages, built-in roles (`pg_*`) and tablespaces (`pg_default`, `pg_global`), and the names of configuration parameters (for `SET` clauses).

**Extension packs.** One per extension, per major version: the objects the extension adds, plus its default schema and relocatability. Generate packs for every contrib extension in the official `postgres` Docker image. Evaluate `postgis` and `pgvector` from their official images and include them if their licences permit shipping extracted names and signatures (state the licence reasoning in the PR). Users create packs for anything else with a library API now (`CatalogPackExtractor`) and a CLI command later (step 21).

**Format.** Deterministic, compact and fast to load (target: a major-version pack under 1.5 MB compressed, loaded lazily in under 100 ms for first lookup). Versioned. Packs are committed under `src/PGDT.Catalogs/packs/`; regeneration is a documented command, not part of the normal build.

**Generator**, `tools/PGDT.CatalogGen`: runs against Testcontainers for each version and extension, records the server minor version used.

**Resolution API** `ICatalog` used by the analyzer: resolve a type by name and search path, function and operator candidates by name, schema and argument count, casts, relation columns, languages, roles, parameters. A `CompositeCatalog` combines the built-in pack, extension packs selected by project References, and the project's own Model. Its answers must say whether a name is *definitely absent* or *unknown*, so callers can follow the precision-over-recall rule.

**Land the `ICatalog` interface and `CompositeCatalog` in a first, small pull request** so step 05 can start in parallel against the interface and a fake in the test kit; the packs and generator follow.

Out: using the catalog for diagnostics (step 05 onward), the `pgdt catalog` CLI command (step 21).

## Acceptance criteria

- Packs exist for 15–19 and the extension set above; the generator reproduces them byte for byte on a re-run against the same server images.
- Spot-check tests per version: `int4`/`integer`/`serial` handling, `now()`, `array_agg` as aggregate, `||` operator overloads, `pg_class.relname` column type, `regclass` casts, `pg_trgm` operators with the extension pack.
- Size and load-time budgets are enforced by tests.
- A test proves a version-specific difference is visible (a function that exists in 18 and not in 15).
- `ICatalog` distinguishes absent from unknown, with tests.

## Documentation

- `docs/agents/catalog-packs.md`: what is in a pack, how to regenerate, how to add an extension, the licence reasoning. Pointer in `AGENTS.md`.
- `docs/user/guides/extensions-and-catalogs.md`: how extensions are referenced, which are built in, what to do for others (command named, marked "available with the CLI v1").
- `THIRD-PARTY-NOTICES.md` if pack content derives from third-party extensions.
- `GLOSSARY.md`: confirm **Catalog pack**.

## Hand-off

Produces: `ICatalog`, `CompositeCatalog`, the pack loader, the generator, the extension list. Step 05 wires `ICatalog` into the analyzer.
