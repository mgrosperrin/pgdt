# 14: Routines and triggers

Depends on: 10, 12, 13 (the query analyzer) · Unblocks: 15, 19 · Size: XL (split into functions and procedures, then triggers, then PL/pgSQL analysis, as separate PRs if needed)

## Goal

Build, compare, script and publish **functions**, **procedures** and **triggers**, with body analysis whose strictness follows the language (decision P8): `LANGUAGE sql` strict, PL/pgSQL best effort.

## Read first

`docs/plan/00-slice-checklist.md`, `docs/plan/00-overview.md` (section 5), `docs/agents/parsing.md` (PL/pgSQL entry point), `docs/agents/element-kinds/view.md` (the query analyzer is reused), `docs/agents/element-kinds/table.md`.

## Scope

**Functions and procedures.** `CREATE [OR REPLACE] FUNCTION|PROCEDURE` with: argument modes (`IN`, `OUT`, `INOUT`, `VARIADIC`), names, defaults, return types (scalar, `SETOF`, `TABLE(...)`, `RETURNS ... trigger`), language, volatility, `STRICT`, `SECURITY DEFINER|INVOKER`, `LEAKPROOF`, `PARALLEL`, `COST`, `ROWS`, `SET` configuration, `SUPPORT`, `TRANSFORM`, body as string, `AS 'obj', 'link'` (C: external, opaque), `BEGIN ATOMIC` bodies, `COMMENT ON`. `ALTER FUNCTION|PROCEDURE` is not a source statement (ADR 0009); the planner uses it as a deployment operation. Identity is name plus input argument types (functions); verify against PostgreSQL 15–19 how `OUT` arguments take part in procedure identity and encode what you find in tests. Languages `sql`, `plpgsql`, `c`, `internal` are known; others (for example `plpython3u`) must come from an extension pack, else a Diagnostic says which extension to reference.

**Body analysis.**

- `LANGUAGE sql` (string body or `BEGIN ATOMIC`): analyze with the query analyzer of step 13, with the function's parameters in scope. Undefined relations, columns and functions are errors when certain, because PostgreSQL itself validates these at creation.
- `LANGUAGE plpgsql`: parse with the PL/pgSQL entry point of step 02, extract embedded SQL expressions and statements, track declared variables, `%TYPE`, `%ROWTYPE`, `RECORD` and loop variables, and run the same analysis in lenient mode. Findings are **warnings** (PostgreSQL does not resolve names inside PL/pgSQL until runtime), configurable per project. Skip `EXECUTE` strings. State clearly in `limitations.md` what is and is not detected.
- Other languages: the body is opaque.
- Dependencies found in bodies create dependency edges so ordering and replace-with-dependents work.

**Comparison.** The body of a `sql` or `plpgsql` function is stored verbatim by PostgreSQL; compare it exactly after normalizing line endings, and emit scripts with LF line endings so the next comparison matches. Attribute differences compare individually. Return type and argument list changes are structural.

**Planning.** `CREATE OR REPLACE` when the signature and return type are unchanged; `ALTER FUNCTION` for attribute-only changes where possible; otherwise drop and recreate with dependents (triggers, views, defaults, policies, constraints). Procedures likewise. Dropping a function that something uses is expanded by the planner, not left to fail.

**Triggers.** `CREATE [OR REPLACE] [CONSTRAINT] TRIGGER`: timing (`BEFORE`, `AFTER`, `INSTEAD OF`), events including `UPDATE OF columns` and `TRUNCATE`, `FOR EACH ROW|STATEMENT`, `WHEN` condition (canonical expression), `REFERENCING` transition tables, deferrable constraint triggers, function arguments, enabled state (`ALTER TABLE ... ENABLE|DISABLE TRIGGER`, `ENABLE REPLICA|ALWAYS`, one of the few `ALTER` forms the CREATE-strict rule accepts because `CREATE TRIGGER` cannot express it) as a managed property. Triggers on tables, views and, once step 16 lands, partitioned tables. Trigger-to-function dependency is an edge.

**Option.** `checkFunctionBodies`: leave PostgreSQL's default (on) unless convergence tests show ordering cases that need it off; record the evidence either way.

Out: aggregates, operators, event triggers, rules (17); privileges and security-definer ownership checks (15).

## Acceptance

The slice checklist, plus: an oracle corpus proving `LANGUAGE sql` strictness matches PostgreSQL and PL/pgSQL never produces an error-severity Diagnostic from body analysis; convergence on functions with every attribute, overloads, defaults and `OUT` forms; replace-with-dependents tests for a function used by a trigger, a column default and a check constraint; a CRLF-source function that converges after publish; a PL/pgSQL corpus of at least 60 realistic functions with the miss and warning counts in the report.

A cross-kind scenario with a Package referenced from the same database (step 20): a plugin function calls a shell function, and a plugin trigger function uses a shell table; both build, publish after the shell, and converge.

## Documentation

`docs/user/objects/routines.md`, `docs/user/objects/triggers.md`, `docs/user/guides/` note on body validation levels, the checklist docs, `docs/agents/element-kinds/routine.md` and `trigger.md`.

## Hand-off

Produces: routine and trigger kinds, PL/pgSQL body analysis, body-derived dependencies. Step 19 (import) and step 23 (completion inside bodies) rely on them.
