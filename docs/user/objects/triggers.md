# Triggers

```sql
CREATE [ OR REPLACE ] TRIGGER name
  { BEFORE | AFTER | INSTEAD OF } { INSERT | UPDATE [ OF column [, ...] ] | DELETE | TRUNCATE } [ OR ... ]
  ON table
  [ REFERENCING { OLD | NEW } TABLE AS name ... ]
  [ FOR EACH { ROW | STATEMENT } ]
  [ WHEN ( condition ) ]
  EXECUTE FUNCTION function ( [ argument [, ...] ] );

CREATE CONSTRAINT TRIGGER name
  AFTER ... ON table
  [ FROM other table ] [ DEFERRABLE [ INITIALLY DEFERRED ] ]
  FOR EACH ROW [ WHEN ( condition ) ]
  EXECUTE FUNCTION function ( ... );

ALTER TABLE table { ENABLE | DISABLE | ENABLE REPLICA | ENABLE ALWAYS } TRIGGER name;
COMMENT ON TRIGGER name ON table IS 'text';
```

A trigger belongs to its table or its view, and can be in any file of the project. `dotnet new pgdt-trigger` makes one with its function.

`ALTER TABLE ... TRIGGER` is one of the few `ALTER` that a script can have, because `CREATE TRIGGER` cannot say it. Name each trigger: `ALL` and `USER` are refused.

`OR REPLACE` and `EXECUTE PROCEDURE` are accepted and change nothing.

PGDT checks that:

- the table, the columns and the function exist, and the function returns `trigger` ([PGDT2067](../diagnostics/PGDT2067.md));
- the clauses go together ([PGDT1055](../diagnostics/PGDT1055.md)), and with the table or the view ([PGDT2068](../diagnostics/PGDT2068.md));
- the condition only uses columns that exist, of rows that the event has ([PGDT2070](../diagnostics/PGDT2070.md));
- in a function in `plpgsql`, `NEW` and `OLD` have the columns that it uses ([what PGDT checks in functions](../guides/function-bodies.md)).

## Order

PostgreSQL runs the triggers of a table for the same event **in the order of their names**. The order of the scripts does not matter.

## Partitioned tables

A trigger `FOR EACH ROW` of a [partitioned table](partitioning.md) is also on all its partitions, and on those to come. PGDT never shows these copies: only the trigger of the table counts, and a change of it reaches them all. A partition cannot have its own trigger with the same name ([PGDT2069](../diagnostics/PGDT2069.md)).

A trigger `FOR EACH STATEMENT` is only on the table that the statement names.

When someone has disabled the copy on one partition only, or given it a comment, PGDT says that it does not manage it ([PGDT0018](../diagnostics/PGDT0018.md)).

## Changes

| Change | What a deployment does |
|---|---|
| New trigger | `CREATE TRIGGER`, after its table and its function |
| Anything but the name, the state and the comment | `CREATE OR REPLACE TRIGGER`. A disabled trigger stays disabled |
| A `CONSTRAINT TRIGGER`, or a trigger that becomes one | The trigger is dropped, then created again: PostgreSQL cannot replace it |
| From `FOR EACH ROW` to `FOR EACH STATEMENT`, or back | The trigger is dropped, then created again: the partitions would keep their copies |
| `ENABLE`, `DISABLE` | `ALTER TABLE ... TRIGGER` |
| Trigger that is not in the source | `DROP TRIGGER`, also when you do not drop the tables that are not in the source |
| Type of a column that the trigger names | The trigger is dropped, then created again after the change |
| Function that is dropped and created again | The trigger too |
| Comment | In place |
| [New name](../guides/renaming.md) | `ALTER TRIGGER ... RENAME` |

A deployment never disables triggers: they run for the rows that your pre-deployment and post-deployment scripts change.

## Not supported yet

- A condition that is not a boolean, or that uses a function which returns several rows: the build accepts it, and the deployment fails without any change.
- Event triggers (`CREATE EVENT TRIGGER`), and triggers of foreign tables.
