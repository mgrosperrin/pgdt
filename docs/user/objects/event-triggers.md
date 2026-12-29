# Event triggers

```sql
CREATE EVENT TRIGGER name ON { ddl_command_start | ddl_command_end | sql_drop | table_rewrite | login }
  [ WHEN TAG IN ( 'command' [, ...] ) ]
  EXECUTE FUNCTION function();
ALTER EVENT TRIGGER name { DISABLE | ENABLE | ENABLE REPLICA | ENABLE ALWAYS };
COMMENT ON EVENT TRIGGER name IS 'text';
```

An event trigger runs a function when someone changes the structure of the database. It belongs to the database and has no schema. `dotnet new pgdt-event-trigger` makes one with its function.

- **The function** has no argument and returns `event_trigger` ([PGDT2076](../diagnostics/PGDT2076.md)).
- **The event `login`** needs PostgreSQL 17, and has no `WHEN`.
- **Only a superuser can create an event trigger**, and own one. Many hosted databases do not give this right.

## Deployments

> An event trigger also runs for the statements of a deployment. If its function fails, the deployment fails.

A new event trigger comes after all the other changes, and one that goes away leaves before them. Those that stay see the deployment. To avoid it, disable them with a [pre-deployment script](../guides/deploying.md):

```sql
ALTER EVENT TRIGGER watch DISABLE;
```

and enable them again in the post-deployment script.

| Change | What a deployment does |
|---|---|
| Comment | `COMMENT ON EVENT TRIGGER` |
| `DISABLE`, `ENABLE` | `ALTER EVENT TRIGGER` |
| Anything else | PostgreSQL cannot change an event trigger. PGDT drops it and creates it again |
| An event trigger that is only in the target | Nothing, unless you ask to [drop what is not in the source](../guides/deploying.md) |

## Not checked

The names of the commands after `TAG IN`. PostgreSQL refuses one that does not exist: the deployment then fails without any change.
