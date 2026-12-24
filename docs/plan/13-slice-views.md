# 13: Views and materialized views

Depends on: 10, 11 · Unblocks: 14, 15 · Size: XL (split into views, then materialized views, then the canonicalizer measurements, as separate PRs if needed)

## Goal

Build, compare, script and publish **views** and **materialized views**. This is the hardest slice for comparing without a shadow database (ADR 0001): PostgreSQL stores a rewritten query, so source text and live definition differ in form even when they mean the same. This step builds the analysis and normalization that make them comparable, and measures how well.

## Read first

`docs/plan/00-slice-checklist.md`, `docs/plan/00-overview.md` (sections 3 and 5: degrade to idempotent, precision over recall), `docs/agents/comparison.md`, `docs/agents/element-kinds/table.md`.

## Scope

**Statements.** `CREATE [OR REPLACE] [TEMP-free] [RECURSIVE] VIEW` with column list, `WITH (security_barrier, security_invoker, check_option)`, `WITH [CASCADED|LOCAL] CHECK OPTION`; `CREATE MATERIALIZED VIEW` with `WITH [NO] DATA`, storage parameters and `USING` access method; `COMMENT ON` views and their columns. `ALTER VIEW` and `ALTER MATERIALIZED VIEW` are not source statements (ADR 0009); the planner uses them as deployment operations. Indexes on materialized views are enabled in this step (step 11's reader and planner gain a materialized-view parent).

**Query analysis.** Resolve every `FROM` item (tables, views, materialized views, subqueries, CTEs, `LATERAL`, set-returning functions with columns from the catalog, `VALUES`, joins including `USING`), every column reference, `*` and `t.*` expansion, output column names and, best effort, types (literals, casts, operators and functions from the catalog, `CASE`, `COALESCE`, `UNION`). A type that cannot be inferred is *unknown*, never an error. Report errors only when certain: unknown relation, unknown column of a known relation, unknown function name or wrong arity for every candidate, ambiguous column that PostgreSQL also rejects. View-on-view dependencies and the output columns are the information step 09 needs for replace-with-dependents.

**Normalization of definitions.** Build a `ViewDefinitionCanonicalizer` on the canonical expression tree of step 08 that maps both the source query and `pg_get_viewdef` output to one canonical form, covering PostgreSQL's rewrites: star expansion, qualification of columns with their relation alias, explicit implicit-casts, redundant parentheses, `IN` lists as `= ANY (ARRAY[...])`, `BETWEEN`, `LIKE` and `ILIKE` operator forms, `NOT IN`, boolean tests, `EXTRACT`, `CURRENT_*`, typed literals and interval syntax, `ORDER BY` ordinals, `DISTINCT ON`, window frames, `FILTER`, grouping sets, and the rest you find in the corpus. Work from a corpus, not from this list.

**Measure it.** The convergence corpus contains at least 150 view queries of increasing difficulty. For each, deploy to a real server, read `pg_get_viewdef`, and canonicalize both sides. The test reports the equal, unequal and Unverifiable counts per PostgreSQL version into the convergence report; the acceptance bar is at least 95% proved equal, and every remaining case classified Unverifiable, never "different".

**Planning.** `CREATE OR REPLACE VIEW` when the output columns are unchanged or only appended; `ALTER VIEW ... SET (...)` for options; otherwise drop and recreate with dependents. Because a normalization miss on a body degrades to `CREATE OR REPLACE VIEW`, the plan must never drop a view only because its body compared unequal (degrade to idempotent). A changed materialized view is dropped and recreated, with a risk note that it must be repopulated (option `populateMaterializedViews`, default true); its indexes are recreated after it.

Out: view privileges and `security_invoker` ownership effects (15), rules (17).

## Acceptance

The slice checklist, plus the 95% corpus bar above, a negative oracle corpus of at least 40 broken queries, a test that a view body change that PostgreSQL treats as the same output signature produces `CREATE OR REPLACE VIEW` and no drop, a test that a column type change on a table under a view and a matview drops and recreates the dependents in the right order and preserves matview indexes.

## Documentation

`docs/user/objects/views.md` (include: what is compared, what Unverifiable means for views, the replace policy), the checklist docs, `docs/agents/element-kinds/view.md` (the canonicalizer's rules and how to extend it from a failing corpus case).

## Hand-off

Produces: view and materialized view kinds, the query analyzer (reused by SQL functions in step 14 and policies in step 15), the canonicalizer, the measured equality report.
