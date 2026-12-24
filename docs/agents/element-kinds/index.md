# Indexes

Code: `src/PGDT.Elements/Indexes`. For users: [indexes.md](../../user/objects/indexes.md). Constraints are in [constraint.md](constraint.md).

## Decisions

- **An index is a child of its table**, `app.t.i`, although PostgreSQL gives it a name in the schema. `GetOtherNames` declares `app.i` among the tables, with `IsOwnName`, so that `COMMENT ON INDEX app.i` finds it. It goes with its table and is not dropped by `dropObjectsNotInSource`, which is about whole elements.
- **The index of a constraint is not an element.** `indexes.sql` leaves it out. `conindid` of a foreign key is the index that it uses, not its own, so only `p`, `u` and `x` count.
- **`IndexDefinition` is what indexes and constraints share**: method, keys, `INCLUDE`, condition, storage parameters, tablespace. `IndexKey` is a key as a `Map`, with an operator in an exclusion constraint.
- **The reader parses what the server writes** (`pg_get_indexdef`, `pg_get_constraintdef`) with the code that binds scripts. There is only one way to understand an index.
- **What is usual is left out**: the server does not write the usual collation, operator class or order, and the resolver removes them from scripts when it knows the type. When it does not, a class that only one side has is Unverifiable, unless the resolver found that it is not the usual one (`IndexKey.IsOperatorClassChosen`).
- **A tablespace is Unmanaged**: a project that says nothing accepts any.
- **`IsInvalid` only comes from the reader** (`indisvalid`, `indisready`, `indislive`), with PGDT0019. A project never wants it, so the index is made again.
- **An index that uses a column whose type changes is made again** (`ColumnKind.UsesChangedType`), as a check is.
- **An index without a name** has a provisional name that nobody can write until `GenerateName` runs. PGDT1036 is an information.

## Validation

`IndexDefinition.Check` knows the clauses that each method of PostgreSQL accepts, and `StorageParameters` their parameters. Methods of extensions are not checked for this, because nothing in the catalog says it. `OperatorClasses` looks classes up in the packs, and accepts a class for a type that is binary compatible, as PostgreSQL does.

A function is refused when the one that the types choose is not `IMMUTABLE`, or when none of the possible ones is. Otherwise nothing is reported: the types are not certain.

## Concurrent builds

`IndexPlan` has three ways to change an index:

| Way | When |
|---|---|
| `Alter` | Only the comment, the storage parameters or the tablespace changed |
| `Swap` | `createIndexesConcurrently`, the table exists, no foreign key uses the index, and all that the old index uses stays as it is: build `<name>_pgdt` with `CONCURRENTLY`, drop the old one, rename |
| Drop and create | Everything else, with `CONCURRENTLY` when the option asks for it, the table exists and no foreign key uses the index |

Only the build is `NonTransactional`. The drop and the rename that follow are in the same transaction. All of it is in the phase `Last` ([ADR 0014](../../adr/0014-concurrent-builds-come-last.md)): a foreign key that is dropped and created again, or a column that changes, is committed before the first build. Step 13 can use the same pattern for the indexes of materialized views.

An index whose dependency is made again goes through the recreation of the planner, which knows nothing of `Swap`.

## Tests

`IndexOracleTests` compares what PGDT and the servers accept. The cases and the mutations of the convergence harness start with `index` and `constraint-`. `IndexTests` has what they cannot say: concurrent builds, an index that is not valid, tablespaces. `GeneratedNameTests` compares about 200 names.
