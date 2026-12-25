# What PGDT checks in functions

PostgreSQL finds some mistakes when it creates a function, and others only when someone calls it. PGDT finds the first ones during the build, before any database sees them.

| Body | A table, a column or a function that does not exist |
|---|---|
| `LANGUAGE sql`, between quotes | Error in the build. PostgreSQL would refuse the function |
| `RETURN ...` or `BEGIN ATOMIC ... END` | Error in the build. PostgreSQL would refuse the function |
| `LANGUAGE plpgsql` | **Warning** in the build. PostgreSQL accepts the function, and a call fails |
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

## Functions in `plpgsql`

PostgreSQL creates such a function without looking for its tables and columns. A wrong name stays hidden until a call reaches it, sometimes weeks later. PGDT looks for them in the build:

```text
app/order_total.sql(6,24): warning PGDT2036: ...
```

It follows the variables (`%TYPE`, `%ROWTYPE`, `record`, those of loops and cursors), the arguments, and `NEW` and `OLD`, whose columns are those of the tables that have a trigger for this function. It also finds the names that are [both a column and a variable](../diagnostics/PGDT2071.md).

These are warnings, with the same codes as the errors of a body in `sql`, because a valid function can look wrong: another one may create the table. PGDT says nothing when it is not certain, for example about:

- a table that the function creates, changes, or names in a text with `TABLE`;
- a temporary table with its schema: `pg_temp.basket`;
- a block that handles `undefined_table`, `undefined_column` or `undefined_function`. `WHEN others` does not count: it would hide a wrong name;
- a body that changes its `search_path` itself, with `SET LOCAL` or `set_config`: PGDT then checks none of its names.

To choose what the build does:

| You want | Write in the project file |
|---|---|
| No function with a wrong name in the package | `<WarningsAsErrors>PGDT2011;PGDT2012;PGDT2014;PGDT2036;PGDT2071</WarningsAsErrors>` |
| None of these warnings | `<CheckPlpgsqlBodies>false</CheckPlpgsqlBodies>` |

### What PGDT does not see in `plpgsql`

- What `EXECUTE` runs.
- The names in `TRUNCATE`, `LOCK`, `COPY` and the other statements that are not queries.
- A variable that is used outside its block.
- A `SELECT` without `INTO` or `PERFORM`, and a `RETURN QUERY` with other columns than the result.
- A wrong value of an enumeration in an assignment: `status := 'unknown'`.
- In the function of a trigger, a table without a schema: it can be a name that the trigger gives with `REFERENCING`.

## A mistake that PGDT does not see

PostgreSQL checks each function once more during a deployment. When it refuses one, the deployment stops, and changes nothing in the database ([PGDT4010](../diagnostics/PGDT4010.md)).

The only exception is a function that calls another one which calls it back. One of them has to be created before the other exists, so PostgreSQL creates it without a look.
