# What PGDT checks in functions

PostgreSQL finds some mistakes when it creates a function, and others only when someone calls it. PGDT finds the first ones during the build, before any database sees them.

| Body | A table, a column or a function that does not exist |
|---|---|
| `LANGUAGE sql`, between quotes | Error in the build. PostgreSQL would refuse the function |
| `RETURN ...` or `BEGIN ATOMIC ... END` | Error in the build. PostgreSQL would refuse the function |
| `LANGUAGE plpgsql` | Not reported yet. PostgreSQL accepts the function, and a call fails |
| Another language | Not reported |

The syntax is checked in `sql` and `plpgsql`.

## Get the most of these checks

1. **Prefer `sql` to `plpgsql`** for a function that only runs queries. PGDT and PostgreSQL then check all of it, and PostgreSQL can make it faster.
2. **Prefer `RETURN` or `BEGIN ATOMIC`** when nothing prevents it. PostgreSQL knows what such a function uses: nobody can drop a table that it needs, and a rename follows by itself.
3. **Write the schema of each name**, or give the function its own search path. PGDT can only check a name when it knows where PostgreSQL looks for it.

```sql
CREATE FUNCTION app.order_count(customer integer) RETURNS bigint
LANGUAGE sql STABLE
BEGIN ATOMIC
    SELECT count(*) FROM app.orders WHERE customer_id = customer;
END;
```

## When a name only exists later

A function in `sql` can use a temporary table that the application creates. PostgreSQL refuses to create such a function, so PGDT does too. Write it in `plpgsql`.

## A mistake that PGDT does not see

PostgreSQL checks each function once more during a deployment. When it refuses one, the deployment stops, and changes nothing in the database ([PGDT4010](../diagnostics/PGDT4010.md)).

The only exception is a function that calls another one which calls it back. One of them has to be created before the other exists, so PostgreSQL creates it without a look.
