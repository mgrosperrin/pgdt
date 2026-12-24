# Constraints

Code: `src/PGDT.Elements/Constraints`. For users: [constraints.md](../../user/objects/constraints.md). Tables are in [table.md](table.md).

## Decisions

- **One kind for the four types**, a child of a table. `Type` says which. `NOT NULL` is not one of them: it is a property of the column.
- **Every way to write a constraint gives the same element**: `ConstraintBinder` makes a table constraint of what is after a column. PostgreSQL does not remember which one it was.
- **A foreign key goes in `Early` and comes in `Late`**, even for a new table. `IsCreatedWithParent` and `IsDroppedWithParent` are false for it. This is why two tables that reference each other need nothing special. The other constraints are created with their table.
- **A foreign key to nothing but a table** (`REFERENCES t`) gets the columns of the primary key when it is resolved, as PostgreSQL does. It depends on the key that it uses, so it is created again when this key changes.
- **Which key it uses** is decided as in `transformFkeyCheckAttrs`: the primary key first when no column is written, otherwise a key with the same columns in any order, not deferrable.
- **The dependency of a check on its columns is `Automatic`**, as the one of a key: PostgreSQL drops the constraint with any of its columns. The planner then has no step for it (see [deployment.md](../deployment.md#the-planner)).
- **A constraint that is only in the Target is dropped**, whatever `dropObjectsNotInSource` says: this option is about whole elements.
- **`NOT VALID` is not something that a script can want.** `IsNotValidated` comes from the reader only. The plan validates the constraint in `Late`.
- **Only the timing of a foreign key changes in place** (`ALTER CONSTRAINT`). Everything else is a new constraint: the server checks the rows, in the transaction.

## Names

`GenerateName` follows `ChooseConstraintName` and `ChooseIndexName`. `GeneratedNameTests` compares about 400 of them with the servers.

- A check has the name of its column when it uses only one. A whole row (`t IS NOT NULL`) does not count as a column.
- The columns of a key or a foreign key are joined, and cut at 63 bytes, before the name is.
- **A name is taken in two places** (`GetOtherNames`): every constraint avoids the ones of the other constraints of the schema when its name is generated, although PostgreSQL accepts them when they are written. The index of a key has a name among the tables, and nobody else can have it.
- PostgreSQL looks at what exists. PGDT looks at the whole project, written names first. A script where a generated name comes before the same written name is refused by PostgreSQL and accepted by PGDT, which writes all the names in its own scripts.

## NOT NULL

A constraint from PostgreSQL 18, a flag of the column before. `NotNullName` is unmanaged, so a project that does not say it accepts any name. The reader leaves out the name that PostgreSQL gives by itself. The columns of a primary key become `NOT NULL` when they are resolved, in every version.

PostgreSQL before 18 accepts `a int NULL PRIMARY KEY`, and PostgreSQL 18 does not. PGDT refuses it everywhere (PGDT1022).

## Versions

| Since | What |
|---|---|
| 18 | `NOT ENFORCED`, `NOT NULL` with a name or as a table constraint |

## Tests

`ConstraintOracleTests` compares what PGDT and the servers refuse. The cases and the mutations of the convergence harness start with `constraint`, `foreign-key` and `primary-key`. `TableTests` publishes changes on tables with rows.
