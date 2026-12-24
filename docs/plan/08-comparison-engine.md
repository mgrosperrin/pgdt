# 08: Comparison engine

Depends on: 05, 06, 07 · Unblocks: 09 · Size: L

## Goal

Compare a Package (Source, the desired state) with a live database (Target, the current state) into a set of Differences, with the normalization framework that makes the comparison trustworthy without any auxiliary database, the `pgdt compare` command, and the convergence test harness that every later slice uses as its acceptance gate. The Target's catalog is read through step 07's reader; compiling the Package needed no database.

## Read first

`docs/plan/00-overview.md` (sections 3 and 5), ADR 0001, 0003, `docs/agents/extension-points.md`, `docs/agents/database-reader.md`.

## Requirements

**Matching and differences.** Match elements by `ElementId`, consulting a rename map (an input that is empty until step 18). A `Difference` is Create (exists only in the Source), Drop (exists only in the Target), Alter (exists in both and differs) or Rename, with a stable id (a hash of kind, name and change content, identical across runs and machines), child differences, and risk flags set by the kind. An Alter lists each changed property with its value **before** (in the Target) and **after** (in the Source), both as normalized text and in raw form, so a user reads "column `price`: type `integer` → `numeric(10,2)`" directly in every output format. Dropping is computed always and filtered afterwards by options, never skipped, so reports can say what exists only in the Target. Every description a user reads is a Message (C13): JSON carries the structured before and after values plus the Message ID and arguments, and the text and Markdown outputs render the Message for the requested culture.

**Provided elements.** Source elements that are external because they come from a same-database Reference (ADR 0011) are never Create, Alter or Drop. They are matched to their Target counterparts only to be reported in a separate `providedByReference` group, so the Target's copy of a referenced package is not listed as "only in the Target". Step 20 builds its reference preflight on this group.

**Filters and ignores.** Schemas included or excluded, element kinds excluded, name patterns, and per-property ignore flags (comments now; kinds add theirs). Options live in `ComparisonOptions`.

**Normalization framework.** A registry of normalizers per property kind. Provide now: identifier case folding; type-name canonicalization using catalog-pack aliases (`int4`/`integer`, `varchar(n)`/`character varying(n)`, `timestamptz`, array spellings); and the **canonical expression tree**, a reusable utility that parses SQL expression text with `PGDT.Parsing`, strips locations, ignores redundant parentheses, and offers a mode that treats casts as transparent. Steps 10, 13 and 14 extend it. A property compared through a normalizer that cannot decide returns *Unverifiable* instead of equal or different, producing a Diagnostic in the 5xxx range.

**`pgdt compare`**: the core use is a Package as `--source` and a live database connection as `--target`. Both options accept more, so the same engine serves the extras: a `.pgproj` (compiled first), and any combination of Package, project and live database (Package against Package, database against database for environment drift). Outputs: text tree, JSON with a `schemaVersion` (the contract of step 21), Markdown. `--fail-on-diff` makes differences exit code 2. Connection options as in step 07.

**Convergence harness** (in `tests/`, reusable by every slice). A `ConvergenceCase` is a directory of definition scripts plus a PostgreSQL version. The harness (1) compiles the scripts, (2) applies the original statements in dependency order to a fresh database through a test-only replayer, (3) reads the database, (4) compares in both directions and expects zero Differences. When step 09 lands it adds (5) generates the script from an empty Target, applies it, expects zero, and (6) mutation cases: change the project, compare, script, apply, expect zero. The harness writes `artifacts/convergence-report.md` listing cases, versions, Unverifiable counts and false-difference counts; step 32 aggregates it.

Out: planning and scripting (09), kind-specific comparers beyond schema and extension, renames (18).

## Acceptance criteria

- Difference ids are stable across runs, operating systems and element ordering.
- A toy external element present in both Models appears only in the `providedByReference` group, never as a Difference.
- Package-to-Package, Package-to-database, project-to-database and database-to-database comparisons work in tests; Markdown and JSON outputs are snapshot-tested, the text and Markdown ones also under the pseudo-locale.
- Convergence harness runs the schema and extension cases on 15–19 with zero Differences.
- Normalizer unit tests cover the type aliases and expression canonicalization (parentheses, locations, cast-transparent mode); Unverifiable propagates to a Diagnostic and to the report.
- Comparing identical inputs is fast: 10,000 elements within a stated budget.

## Documentation

- `docs/user/guides/comparing.md`, `docs/user/reference/output-formats.md` (compare outputs), `docs/user/reference/cli.md` section for `compare`, `docs/user/concepts.md` (Difference, Unverifiable, convergence, in user words).
- `docs/agents/comparison.md` (matching, normalizers, how to write a comparer for a kind, how to add convergence cases); update `testing.md` with the harness; pointer in `AGENTS.md`.
- `GLOSSARY.md`: confirm **Difference**, **Source** / **Target**, **Convergence**, **Unverifiable**.
- `docs/schemas/compare-result.schema.json`.

## Hand-off

Produces: `ComparisonResult`, normalizer registry and the canonical expression tree, `pgdt compare`, the convergence harness. Step 09 plans from `ComparisonResult`.
