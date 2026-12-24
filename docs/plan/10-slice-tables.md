# 10: Sequences and tables

Depends on: 09 · Unblocks: 11–19 · Size: XL (split into sequences, then tables, then constraints, as separate PRs if needed)

## Goal

Build, compare, script and publish **sequences** and **tables** end to end, the first slice with children, implicit elements and data at risk. This slice validates the element-kind contract against reality; amend it by ADR if it does not fit (ADR 0006).

## Read first

`docs/plan/00-slice-checklist.md` (all of it applies), `docs/plan/00-overview.md`, `docs/agents/extension-points.md`, `docs/agents/comparison.md`, `docs/agents/deployment.md`.

## Scope

**Sequences.** `CREATE SEQUENCE` with all options, including `OWNED BY` (inside the `CREATE`, per the CREATE-strict rule of ADR 0009), and `COMMENT ON`. Compare `AS` type, start, increment, min, max, cache, cycle, owned-by. The current value is runtime state and is never compared or deployed.

**Tables.** Regular and `UNLOGGED`-free tables (storage and persistence belong to step 16; reject with a Diagnostic until then). Columns with: type (built-in, array, domain and user types, resolved; `varchar(n)`, `numeric(p,s)`, `timestamp(p)` modifiers), collation, `NOT NULL`, default expression, `GENERATED ALWAYS AS (expr) STORED` (and `VIRTUAL` on 18+), identity (`GENERATED ALWAYS|BY DEFAULT AS IDENTITY (sequence options)`), `serial`, `bigserial`, `smallserial` (expanded by the binder into a sequence, a default, and `OWNED BY`, exactly as PostgreSQL does). `CREATE TABLE ... (LIKE other ...)` is expanded during the expand phase.

**Constraints.** Primary key, unique (including `NULLS NOT DISTINCT`), check (including `NO INHERIT`), foreign key (`MATCH`, `ON DELETE`, `ON UPDATE` actions and column lists, `DEFERRABLE`, `INITIALLY`), `NOT ENFORCED` on 18+, declared inline on a column or as table constraints inside the `CREATE TABLE`; `ALTER TABLE ... ADD CONSTRAINT` is rejected by the CREATE-strict rule (ADR 0009) with a Diagnostic that shows the inline form, and a foreign key may reference a table defined in any file because order never matters. Exclusion constraints, index options on key constraints and `WITHOUT OVERLAPS` are step 11; reject them with a Diagnostic until then.

**Foreign keys use the `Early` and `Late` phases of the plan** (step 09): a foreign key to add or recreate is created at the very end of the Deployment script, and one to drop, or that sits on a table or column being altered or replaced, is dropped before any structural change. Every other constraint is created with its table or added in the `Main` phase.

**Unnamed objects.** PostgreSQL names unnamed constraints, sequences and indexes by an algorithm (`t_pkey`, `t_col_key`, `t_col_check`, `t_col_fkey`, `t_col_seq`, and from 18 `t_col_not_null`; truncation to 63 bytes and a numeric suffix for uniqueness). Reproduce it exactly so unnamed objects compare equal to the live database, and verify against real servers on 15–19 in oracle tests. Warn that unnamed constraints are fragile.

**Version differences to handle in the reader and comparer.** `NOT NULL` is a catalog constraint from 18 and a column flag before; generated columns can be virtual from 18; `ALTER COLUMN ... SET EXPRESSION` exists from 17; verify each claim against the server before relying on it.

**Changes and their scripts.** Add column (volatile default rewrites the table: flag it), drop column (data loss), alter type (generate `USING col::newtype` only when an assignment cast exists; otherwise a Diagnostic asking for a pre-deployment script; narrowing is data loss), set or drop `NOT NULL` (setting on a column that may hold nulls is a possible failure: guard it like data loss), default and identity changes, generation expression changes, constraint add, drop and replace, comments, drop table (data loss). **Column order differences never trigger a rebuild; new columns are appended** (decision P9); document it.

**Expressions.** Defaults, generated expressions and checks go through the canonical expression tree of step 08, extended here for the catalog's rewrites (explicit casts added to literals such as `'x'::text`, parenthesization, `nextval('seq'::regclass)`). A default that cannot be compared reliably is Unverifiable, and the resulting operation is a harmless `SET DEFAULT`.

**Dependencies.** Column types, domains, sequences, functions used in defaults or checks, referenced tables and columns.

Out: indexes beyond key constraints (11), enum and composite types (12; until then a column of such a type resolves only if the type is external), partitioning, inheritance, storage parameters, tablespaces, persistence (16), owners and privileges (15).

## Acceptance

The slice checklist, plus: a convergence corpus of at least 40 tables of realistic shape (wide tables, composite keys, self-referencing and mutually referencing foreign keys, every default style, every identity and generated form); a naming-algorithm oracle test comparing generated names with the server's for at least 50 name combinations including truncation; a golden script showing foreign keys last for a schema with mutual references; a convergence mutation test per change type above; a publish test that inserts rows, applies a rename-free change set, and asserts the data survived.

## Documentation

`docs/user/objects/sequences.md`, `docs/user/objects/tables.md` (including the column-order rule and the naming rules), the checklist docs, `docs/agents/element-kinds/table.md` (the naming algorithm and version differences are the gotchas to record).

## Hand-off

Produces: sequence and table kinds, the extended canonical expression tree, the first real children and implicit elements. Slices 11, 12, 13, 14, 16, 17, 18 build on it.
