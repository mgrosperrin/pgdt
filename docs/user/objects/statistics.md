# Extended statistics

```sql
CREATE STATISTICS name [ ( { ndistinct | dependencies | mcv } [, ...] ) ]
  ON { column | ( expression ) } [, ...] FROM table;
ALTER STATISTICS name SET STATISTICS number;
COMMENT ON STATISTICS name IS 'text';
```

Extended statistics tell PostgreSQL that some columns go together, such as a city and its code, so that it chooses better plans. `dotnet new pgdt-statistics` makes some.

- **The table** can be a table, a partitioned table or a materialized view.
- **They have a schema of their own**, which can be another one than the schema of the table. They do not follow a table that goes to another schema.
- **One expression alone** needs no other column, and then takes no list between parentheses.
- **PGDT checks** the columns, the functions, and that PostgreSQL can sort the types ([PGDT2028](../diagnostics/PGDT2028.md)). The other rules of PostgreSQL are [PGDT1062](../diagnostics/PGDT1062.md).
- **The largest target** is 10000. PostgreSQL lowers a larger one, and so does PGDT.

PostgreSQL computes them with `ANALYZE`, or when autovacuum does it. A deployment does not run `ANALYZE`.

## Changes

| Change | What a deployment does |
|---|---|
| Comment | `COMMENT ON STATISTICS` |
| `SET STATISTICS` | `ALTER STATISTICS` |
| Anything else | PostgreSQL cannot change them. PGDT drops them and creates them again: they are empty until the next `ANALYZE` |
| Statistics that are only in the target | Nothing, unless you ask to [drop what is not in the source](../guides/deploying.md) |

## Not supported yet

`CREATE STATISTICS ON ...` without a name ([PGDT1021](../diagnostics/PGDT1021.md)).
