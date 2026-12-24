# 18: Refactorlog and renames

Depends on: 10 · Unblocks: 23 · Size: M

## Goal

Let a rename in the project be deployed as a rename, preserving data, instead of a drop and a create. Implement the refactorlog (ADR 0003): a project file, shipped in the Package, applied statelessly during comparison, and the tooling that records a rename and propagates it through the scripts.

## Read first

`docs/plan/00-overview.md`, ADR 0003, `docs/agents/comparison.md`, `docs/agents/deployment.md`, `docs/agents/compiler.md`.

## Requirements

**Format** (`*.refactorlog.json`, a `Refactorlog` item added by default globs in step 06; the Package already reserves `refactorlog.json`): an ordered list of operations, each with a GUID id, a UTC timestamp, an operation kind (`rename`, `move-schema`), the element kind, the `from` and `to` names (with parent where the element is a child, such as a column of a table). Several files merge by timestamp then id; duplicate ids are ignored; unknown operation kinds are a warning. Ship a JSON Schema. Chains collapse: A to B then B to C acts as A to C.

**Semantics, stateless.** An operation takes effect during comparison when and only when the Source contains `to` and not `from`, and the Target contains `from` and not `to`: the pair is then matched as one element and the Difference is a Rename plus whatever properties also changed. If the Target contains both names, report an ambiguity Diagnostic (5xxx) and treat them as unrelated (drop and create semantics, with data-loss protection). In every other case the operation is ignored, which is what makes re-running a log harmless. A kind declares what is renameable and how (`ALTER ... RENAME TO`, `SET SCHEMA`); the planner orders renames before alterations and updates the names used by later operations.

**Dependents.** PostgreSQL tracks dependencies by identifier, so renaming a table does not require recreating views over it; make sure the comparison does not report spurious body differences afterwards (the live view bodies show the new name already) and cover it in tests.

**`pgdt refactor`**: `rename` records an operation and, by default, edits the definition scripts through the compilation's reference spans so the `CREATE` and every reference change together (textual edits, not a reformat of files); `--no-propagate` only records. References inside PL/pgSQL bodies and dynamic SQL cannot be edited reliably: list them as candidates for manual review. `list` prints operations; `prune` removes operations with confirmation. The edit engine returns a neutral list of text edits that the language server of step 23 reuses.

Out: IDE integration (23, 24, 27).

## Acceptance

- Convergence mutation cases with data for every kind landed when this step merges (at least schema, sequence, table, column and constraint; index, view, type and routine as their steps have landed): rename, publish, assert the rows survive and a second comparison is empty. Each slice that lands after this step adds its own rename case (slice checklist, item 7).
- Idempotence: apply the same log again, no change; the ambiguity Diagnostic fires when both names exist; a chain renames in one step.
- `pgdt refactor rename` on a multi-file project rewrites exactly the right spans, verified by recompiling and comparing the Model to the expected one.

## Documentation

`docs/user/guides/renaming.md`, `docs/user/reference/refactorlog.md`, `docs/user/reference/cli.md` section for `refactor`, diagnostics pages, `docs/agents/comparison.md` (rename matching) and `docs/agents/compiler.md` (edit engine), `docs/schemas/refactorlog.schema.json`; `GLOSSARY.md`: confirm **Refactorlog**; the item templates for a new refactorlog file.

## Hand-off

Produces: the refactorlog model and file, the rename-aware comparison and planning, `pgdt refactor`, the edit engine for step 23.
