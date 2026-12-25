# Partitions, inheritance and storage

Code: `src/PGDT.Elements/Tables`. For users: [partitioning.md](../../user/objects/partitioning.md). Decisions: [ADR 0018](../../adr/0018-partitions-only-say-what-is-their-own.md). Tables in general are in [table.md](table.md).

## Where things are

| Class | What it does |
|---|---|
| `TableMerge` | Gives a table the columns of the tables after `PARTITION OF` or `INHERITS`, as `MergeAttributes` does, when templates are expanded. It removes the checks that are the same |
| `TableInheritance` | What a table gets from another one: parents, checks, indexes, types of the keys, comparison of bounds. `Translate` says the columns of one table with the names of another |
| `PartitionBound` | A bound: canonical text, order, overlap |
| `TableValidator` | What only the whole Model tells: bounds, overlaps, keys, repeated indexes |
| `TablePlan` | The statements of a table without its columns and constraints |
| `ColumnStorage` | The usual `STORAGE` of a type |

## Decisions

- **`ImpliedBy` of a column is the column that it comes from.** `ColumnKind.Compare` returns Equal when both sides have the value of their origin. `IsLocal` says that the script also writes the column: such a column stays when the parent goes.
- **`DerivedConstraints` and `DerivedIndexes`** have `name.origin` for each copy. Only the reader sets them, and `PropertyComparison.NotCompared` keeps them out of differences. `DETACH` leaves the copies in the table, so the plan drops those that would not be made again.
- **`Leave` is in `Early`, `Join` in `Final`.** `Join` first adds the checks that are missing, because `ATTACH` wants them. It never adds keys nor indexes: PostgreSQL makes them, or takes the ones that match.
- **A change of the key is a replacement of the table** (`MustReplace`, `TableInheritance.IsReplaced`), and of the tables between it and its partitions. `IsMoved` finds the partitions that must leave and come back.
- **A partitioned table has no rows.** Its `DataLossCondition` looks into the partitions that go with it, and not into those that the project keeps.
- **The default value of a partition is its own.** `ALTER TABLE p ALTER COLUMN b SET DEFAULT` changes all the partitions, so the plan of `p` sets the ones of the partitions again.
- **Hidden dependencies.** The reader adds the copies to the dependencies as parts of their table (`DatabaseReader`): a view that uses the key of a partition depends on the table. What a copy itself needs is left out: its origin needs the same. Otherwise a table would depend on the columns of its own checks, and go with them.
- **A check can be a copy and local too** (`conislocal`), when the script wrote it in both tables. `LocalChecks` has these names: dropping the one of the parent leaves them, so `ConstraintPlan.Drop` drops them after.
- **`DROP COLUMN` uses `ONLY` when another table keeps the column** (`ColumnPlan.IsKeptBelow`), and the copies that nobody keeps then go one by one. The condition of the data loss also reads `ONLY` this table. When the column comes back at once, there is no `ONLY`: `ADD COLUMN` would find the old ones.
- **`SET STATISTICS` reaches the copies of the column**, in PostgreSQL and in `ColumnKind.Resolve`. `ALTER TABLE ONLY` does not (`IsStatisticsAlone`).
- **`REPLICA IDENTITY USING INDEX` is a property of the index** (`IndexDefinition.IsReplicaIdentity`), so that it is set again when the index is made again. `TableKind.ReplicaIdentity` only says `index`.
- **Storage parameters** are `IndexDefinition.Storage`, as for indexes and materialized views. Those of the TOAST table have the prefix `toast.`.

- **Values of enumerations in bounds.** Nothing in a bound says its type, so `TableKind` renames its texts with the types of the keys (`TableInheritance.KeyTypesOf`), and `PartitionBound` compares them as texts (`Enumeration`).

## Traps

- PostgreSQL gives `relispartition` indexes and `conparentid` constraints. For `INHERITS`, `conparentid` is 0 and only `coninhcount` tells.
- A foreign key to a partitioned table has one more row in `pg_constraint` for each partition of that table.
- The order of the columns of a partition that was attached is its own, so `attnum` of the table means nothing in it.
- PostgreSQL 15 refuses `WITH` on a partitioned table with SQLSTATE `22023`, and the next versions with `42809`.
- `STORAGE` in `CREATE TABLE` needs PostgreSQL 16. For 15, the plan uses `ALTER COLUMN ... SET STORAGE`.
- `SET ACCESS METHOD` of a partitioned table needs PostgreSQL 17. A partition then follows its table when it is created.
- PostgreSQL 15 and 16 cannot add an identity column to a partitioned table that has partitions.
- `MINVALUE` in a bound is a column name for the parser: `PartitionBound.Of` handles it.

## Tests

The cases of the convergence harness start with `partition`, `inherits` and `table-storage`. `InheritanceChangeTests` has changes on databases with rows: add a line there for what must not lose them. `PartitionTests` has what they cannot say: what is not an element, rows that stay, risks. `PartitionOracleTests` compares what PGDT and the servers accept.
