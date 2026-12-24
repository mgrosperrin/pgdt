# 17: Other object families

Depends on: 10 · Unblocks: none · Size: L (several independent sub-slices)

## Goal

Cover the rarer PostgreSQL object families so that import (step 19) and real databases do not hit "unsupported" walls. Each family below is its own sub-slice with its own PR and the full slice checklist; implement them in this order unless the owner reorders.

## Read first

`docs/plan/00-slice-checklist.md`, `docs/agents/extension-points.md`, one finished kind's page as the pattern.

## Families, in order

1. **Collations** (`CREATE COLLATION`, providers libc and icu, deterministic flag).
2. **Aggregates** (`CREATE AGGREGATE` with state function, final function, combine function, moving-aggregate options, ordered-set forms), **operators** (`CREATE OPERATOR` and the commutator, negator, restrict, join functions), **operator classes and families**, **casts** (`CREATE CAST`). Base types stay rejected.
3. **Foreign data**: foreign data wrapper, foreign server, foreign table, and user mapping. Options are key/value bags. A user mapping that carries a secret option (`password`, `sslpassword`) is rejected with a Diagnostic, because a Deployment script would have to contain the secret (rule C10); the Diagnostic points to the guide on provisioning such mappings outside PGDT. Mappings without a secret (for example `user` only, or `use_scram_passthrough` where the server version supports it) are modeled.
4. **Event triggers**, **rules** (`CREATE RULE`), **extended statistics** (`CREATE STATISTICS`).
5. **Text search**: configuration, dictionary, parser, template.
6. **Publications** (subscriptions are rejected: they hold connection secrets and are cluster-level), **languages**, **conversions**, **transforms**, **security labels**, and standalone `COMMENT` targets not covered elsewhere.

## Rules

- Anything not implemented here keeps producing a Diagnostic naming the family (never silently ignored); update the unsupported-statement list and its documentation as families land.
- Re-order, drop or defer a family by recording it in the PR and in `docs/user/limitations.md`.
- Each family adds its templates, user page (or a section of `docs/user/objects/other-objects.md`), agent page, convergence corpus and mutation cases.

## Acceptance

The slice checklist, per family; at the end `docs/user/limitations.md` lists exactly the families still unsupported, each with its Diagnostic code.

## Hand-off

Produces: the remaining kinds. Step 32 uses the unsupported list as input to its compatibility statement.
