# 11: Indexes

Depends on: 10 · Unblocks: 15 (soft), 16 · Size: L

## Goal

Build, compare, script and publish **indexes** and the index-backed constraints: the full `CREATE INDEX` surface, exclusion constraints, and the index options on primary key and unique constraints.

## Read first

`docs/plan/00-slice-checklist.md`, `docs/agents/element-kinds/table.md`, `docs/agents/deployment.md`.

## Scope

- `CREATE INDEX [UNIQUE] [CONCURRENTLY] [IF NOT EXISTS] name ON [ONLY] table USING method (...)`: methods btree, hash, gist, spgist, gin, brin (and methods contributed by extension packs); key columns and expressions, collation, operator class and its parameters, sort order and `NULLS FIRST|LAST`, `INCLUDE`, `NULLS NOT DISTINCT`, partial `WHERE`, `WITH (storage parameters)`, tablespace as an external reference. Indexes on materialized views are accepted once step 13 lands; until then reject them with a Diagnostic that says so.
- Exclusion constraints, `USING INDEX TABLESPACE`, `INCLUDE` and storage parameters on `PRIMARY KEY` and `UNIQUE` constraints, and `WITHOUT OVERLAPS` / `PERIOD` on 18+ if the server representation allows reliable comparison; otherwise reject with a Diagnostic and record the limit.
- Validation: an expression in an index must use only `IMMUTABLE` functions (known from the catalog or the Model, certain only when the volatility is known); the operator class must exist for the method and the column type; the columns must exist.
- The catalog reader links a constraint to its backing index and excludes the index from the element list. It reports invalid indexes (`indisvalid = false`) as a Diagnostic and does not treat them as present.
- Expressions and predicates use the canonical expression tree.
- Planning: a changed index is dropped and recreated; with the option `createIndexesConcurrently` (default false) the plan uses `CREATE INDEX CONCURRENTLY` in non-transactional batches and creates the replacement under a temporary name before swapping, so reads are never left without an index; document the lock behaviour of each path. A changed constraint-backed index goes through `ALTER TABLE ... DROP/ADD CONSTRAINT`. Index renames come from step 18.

Out: partitioned-index specifics (16), extended statistics (17).

## Acceptance

The slice checklist, plus: convergence cases covering every access method and each option above on 15–19; an oracle test that expression indexes with a volatile function are rejected like PostgreSQL does; a publish test with the concurrent path proving a plan with one non-transactional batch executes; a test that an invalid index in the Target yields the Diagnostic and a recreate.

## Documentation

`docs/user/objects/indexes.md`, the checklist docs, `docs/agents/element-kinds/index.md`; update `docs/user/objects/tables.md` where key constraints gained options.

## Hand-off

Produces: the index kind, the constraint-to-index linkage, the concurrent-build planning pattern reused by step 13 for materialized views.
