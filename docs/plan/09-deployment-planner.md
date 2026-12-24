# 09: Deployment planner and publish

Depends on: 08 · Unblocks: 10–21 · Size: XL

## Goal

Turn Differences into an ordered Deployment plan, generate a reviewable Deployment script, execute it safely, and report on it, with `pgdt script`, `pgdt publish` and `pgdt report`. The kinds still available are schema and extension; the planner is generic and is tested with toy kinds for everything else.

## Read first

`docs/plan/00-overview.md` (sections 3, 5, decision P10), ADR 0001, 0003, 0004, `docs/agents/comparison.md`, `docs/agents/extension-points.md`.

## Requirements

**Planner.** Classify each Difference into operations produced by the kind (create, drop, alter in place, replace, rename), each carrying SQL, description, `DataLoss`, `NonTransactional`, `RequiresExclusiveLock` and the reason it exists. Order them by phase first: `Early` operations (dropping every foreign key that is removed, changed, or sits on a table or column being altered), then `Main`, then `Late` operations (creating every new or recreated foreign key, always at the very end of the script, in a stable order). Within a phase, order with both dependency graphs: the Source graph for creates and the Target graph (from `pg_depend`, step 07) for drops and replaces. When a replace would break dependents that are otherwise unchanged, expand the plan to drop and recreate those dependents from their Source definitions around it. Break breakable cycles by splitting an operation into create plus late add. Every operation can explain itself.

**Script generation.** Sections: header (tool version, package, target version), variables, pre-deployment scripts, grouped operations, post-deployment scripts, footer; `-- pgdt: step N/M` markers so execution errors map back to steps. All identifiers qualified and quoted; function bodies in dollar quotes with a tag that cannot occur in the body; never rely on `search_path`. Output is deterministic.

**Transactions.** Mode `single` (default): one transaction for all transactional operations; operations flagged `NonTransactional` (for example `CREATE INDEX CONCURRENTLY`, some `ALTER TYPE`) run in their own batches with commit boundaries around them. Modes `perBatch` and `none`. Optional `lock_timeout`, `statement_timeout`.

**Data-loss protection.** Operations flagged `DataLoss` raise a Diagnostic (4xxx). With `blockOnPossibleDataLoss` (default true) the script contains a guard that aborts when the table has rows, and `pgdt publish` runs the same checks first. An explicit option allows data loss.

**Executor.** Npgsql execution in batches split by the statement splitter of step 02 (dollar quotes, quoted identifiers, comments), progress events, cancellation, errors mapped to the failing step. `--dry-run` executes in a transaction and rolls back, marking non-transactional batches as not validated.

**Roles preflight.** If the plan mentions roles, the script begins with a check that they exist and aborts with a clear message otherwise (ADR 0004).

**Preflight checks** are pluggable: a check runs after the live catalog is read and before planning, can block with a Diagnostic or add warnings, and is listed by `pgdt report`. The roles check above is the first; step 20 adds the reference check and the shared-database drop guard.

**Pre- and post-deployment scripts and variables.** Variables are `${Name}`, supplied by `--var Name=Value` or the profile; an undefined variable is an error. The scripts are copied into the plan verbatim.

**Publish profile** (`<name>.publish.json`) holding options and variables; a connection is referenced by name or environment variable, never stored with secrets. Command-line flags override the profile. Ship its JSON Schema. Core options: `dropObjectsNotInSource` (default false), `blockOnPossibleDataLoss` (true), `includeSchemas`, `excludeSchemas`, `excludeObjectTypes`, `excludeObjects`, `ignoreComments`, `transactionMode`, `lockTimeout`, `statementTimeout`, `commandTimeout`, `variables`, `onUnverifiable` (`warn`, `ignore`, `fail`; default `warn`). Kinds add options through the same mechanism.

**User-facing text.** Operation descriptions, reasons, risk notes, report sentences, progress events and execution errors are Messages (C13): `pgdt report` renders them for the requested culture and its JSON carries IDs, arguments and structured values. The Deployment script is an artifact, not a screen: its header, step markers, comments and the text raised by in-script guards (the data-loss guard, the roles preflight) are English and culture-independent, and the executor wraps the database's own message in a rendered Message of its own. Numbers and identifiers in generated SQL use the invariant culture.

**Commands.** `pgdt script` writes the script; `pgdt report` summarizes the plan (counts by kind and operation, risks, data loss, non-transactional steps, ordering) as text, Markdown or JSON; `pgdt publish` plans, checks and executes. Source and Target specifiers as in step 08.

**Kinds in this step**: schema (create, drop, rename, comment, owner kept for step 15) and extension (create, `ALTER EXTENSION UPDATE`, drop with the dependent warning). Extension creation may need privileges: report this as a risk, not a failure.

Out: kind-specific alter logic for other families, partial deployment by difference id (step 21), renames (18).

## Acceptance criteria

- Golden-script tests (`Snapshot.Sql`) per scenario, stable across runs.
- Dependency ordering tests with toy kinds: replace with dependents, deep chains, a breakable cycle, and an unbreakable cycle reported with its members.
- Phase tests: a toy foreign-key kind proves that every foreign key drop precedes all `Main` operations and every foreign key creation follows them, including two tables that reference each other (no cycle remains) and a column type change under a foreign key.
- Transaction batching test with a non-transactional operation in the middle.
- With real PostgreSQL 15–19: publish on schemas and extensions converges (compare after publish is empty); a data-loss guard aborts on a non-empty table (toy-created in the test) and leaves it intact; `--dry-run` rolls back; the roles preflight message is shown for a missing role.
- Secrets never appear in scripts, reports or logs (test).
- Scripts are byte-identical when generated under `en-US`, `fr-FR` and `tr-TR`; the report renders under the pseudo-locale with every argument intact.
- Mutation convergence cases run in the harness of step 08.

## Documentation

- `docs/user/guides/deploying.md`, `docs/user/reference/publish-profile.md` (every option: default, effect, example), `docs/user/reference/cli.md` for `script`, `publish`, `report`, `docs/user/guides/deploying.md` sections on transactions, data-loss protection, variables, pre- and post-deployment scripts.
- `docs/agents/deployment.md` (planner stages, how a kind plans, the operation flags), update `extension-points.md` and `testing.md`; pointer in `AGENTS.md`.
- `GLOSSARY.md`: confirm **Deployment plan**, **Deployment script**, **Publish**, **Publish profile**, **Data loss**.
- `docs/schemas/publish-profile.schema.json`, `docs/schemas/report.schema.json`.

## Hand-off

Produces: the planner and its operation model, script generator, executor, report, publish profile, the option mechanism. From here every slice delivers build, compare, script and publish for its kind.
