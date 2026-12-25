# Triggers

Code: `src/PGDT.Elements/Triggers`. For users: [triggers.md](../../user/objects/triggers.md).

## Decisions

- **A trigger is a child of its table or view**, `trigger:app.t.x`. It goes with its table, and `dropObjectsNotInSource` does not protect it.
- **A copy on a partition is not an element.** `triggers.sql` leaves out those with `tgparentid`. The state and the comment of a copy can differ from those of the trigger of the table: they are then unmanaged (PGDT0018).
- **`FROM` can name a view of the table itself.** The dependency is breakable, and such a trigger comes in the phase `Late`.
- **A trigger that changes between `ROW` and `STATEMENT` is dropped first**: `CREATE OR REPLACE` leaves the old copies on the partitions, and the reader does not show copies.
- **The state is a property** (`State`), from `ALTER TABLE ... ENABLE | DISABLE TRIGGER`. `null` is the usual one. `ALTER TABLE ONLY` on a partitioned table is refused, because the copies would not follow.
- **`UPDATE OF` is sorted**: PostgreSQL gives no meaning to the order. A list on a table names columns, which are normal dependencies, because PostgreSQL refuses to drop or convert such a column.
- **A constraint trigger is never replaced**: PostgreSQL refuses `OR REPLACE`. It also takes a name among the constraints of its table (PGDT1027).
- **`CREATE OR REPLACE` enables the trigger again**, and keeps its comment. `TriggerPlan` gives the state back.

## The condition

`TriggerCondition` reads `WHEN` as `SELECT WHERE condition`, with `QueryParameters.RowsOf`: the rows `old` and `new` are two items, numbered -1 and -2, that the analyzer of queries sees like any table ([view.md](view.md)). So the resolution, the comparison and the renames are those of a query. What only counts for a trigger is in `TriggerResolver`: the values that do not exist (PGDT2070), no subquery, no aggregate.

`OLD.* IS DISTINCT FROM NEW.*` comes back from the server as `old.* IS DISTINCT FROM new.*`, and does not depend on any column. On a view it is written by columns.

## Functions

The function is a complete name (`Function`), because it can be the one of an extension. `TriggerRows` goes the other way: the function records the columns of `NEW` and `OLD` that it uses (`RoutineDefinition.RowColumns`), and its validator looks for them in the tables that have a trigger for it. One table that has the column is enough, because the function can test `TG_TABLE_NAME`.

## Traps

- A trigger on a partitioned table goes to partitions that are attached later. Attaching a table that has a trigger with the same name fails: the planner drops this one first.
- A view cannot `DISABLE TRIGGER`.
- Arguments are texts, and a negative number is a syntax error.

## Tests

`TriggerOracleTests` for what PGDT and the servers accept, cases and mutations `trigger-*`, and `TriggerTests` for what a deployment keeps.
