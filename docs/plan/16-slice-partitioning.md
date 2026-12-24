# 16: Partitioning and storage

Depends on: 10, 11 · Unblocks: none · Size: L

## Goal

Build, compare, script and publish **partitioned tables**, **inheritance**, and the **storage and persistence properties** of tables, indexes and materialized views.

## Read first

`docs/plan/00-slice-checklist.md`, `docs/agents/element-kinds/table.md` and `index.md`, `docs/agents/deployment.md`.

## Scope

- **Partitioned tables**: `PARTITION BY RANGE|LIST|HASH (columns or expressions)`; **partitions**: `CREATE TABLE ... PARTITION OF parent FOR VALUES ...|DEFAULT` and sub-partitioning. `ATTACH` and `DETACH PARTITION` are never source statements (ADR 0009); the planner uses them as deployment operations. The catalog reader must not report anything PostgreSQL derives from the parent (child indexes, child constraints, inherited columns) as separate elements: use `pg_inherits`, `relispartition` and the parent links of indexes and constraints.
- **Changes**: bounds change is detach plus attach with a risk note (the attach scans the table); partition key change is a table replace and is data loss; adding a partition is create; dropping one is data loss. Default partition interactions are validated.
- **Partitioned indexes and constraints**: `CREATE INDEX ... ON ONLY`, attach of child indexes, unique keys that must include the partition key (a certain error when violated).
- **Inheritance**: `INHERITS (parent, ...)` and merged column definitions; `NO INHERIT` checks.
- **Storage and persistence**: `UNLOGGED`, `WITH (fillfactor, autovacuum_*, toast.*, ...)` as a typed property bag compared by name, `TABLESPACE` (an external reference, never created), `USING` access method, column `STORAGE` and `COMPRESSION` (inside the `CREATE TABLE`), and, as the few accepted `ALTER` forms because `CREATE` cannot express them, column `SET STATISTICS` and `REPLICA IDENTITY`. Also on indexes and materialized views where PostgreSQL allows them. Reloptions not recognized by the server version are a Diagnostic.
- Triggers and policies on partitioned tables follow the rules of steps 14 and 15.

Out: temporary tables (rejected in step 05), `ALTER TABLE ... SET LOGGED` runtime concerns beyond emitting the statement with a rewrite risk note.

## Acceptance

The slice checklist, plus: convergence on a hierarchy of at least three levels with default partitions and indexes; a test that child indexes and constraints are never listed as elements; attach and detach plans with data present (rows survive, rows outside new bounds are rejected by PostgreSQL and the plan reports that risk beforehand); inheritance corpus; storage parameter mutation cases.

## Documentation

`docs/user/objects/partitioning.md`, update `docs/user/objects/tables.md` for storage properties, the checklist docs, `docs/agents/element-kinds/partitioning.md`.

## Hand-off

Produces: partitioning and inheritance support, the reloption bag, the derived-object filtering rules used by step 19's import.
