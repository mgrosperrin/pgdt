# Functions and procedures

```sql
CREATE [ OR REPLACE ] FUNCTION name ( [ [ IN | OUT | INOUT | VARIADIC ] [ argument ] type [ DEFAULT value ] [, ...] ] )
  [ RETURNS type | RETURNS SETOF type | RETURNS TABLE ( column type [, ...] ) ]
  LANGUAGE language
  [ WINDOW ] [ IMMUTABLE | STABLE | VOLATILE ] [ STRICT | CALLED ON NULL INPUT ] [ [ NOT ] LEAKPROOF ]
  [ SECURITY DEFINER | SECURITY INVOKER ] [ PARALLEL { UNSAFE | RESTRICTED | SAFE } ]
  [ COST number ] [ ROWS number ] [ SUPPORT function ] [ TRANSFORM { FOR TYPE type } [, ...] ]
  [ SET setting { TO | = } value ] ...
  { AS 'body' | AS 'library', 'symbol' | RETURN expression | BEGIN ATOMIC ... END };

CREATE [ OR REPLACE ] PROCEDURE name ( [ argument [, ...] ] )
  LANGUAGE language
  [ SECURITY DEFINER | SECURITY INVOKER ] [ TRANSFORM ... ] [ SET ... ]
  { AS 'body' | AS 'library', 'symbol' | BEGIN ATOMIC ... END };

COMMENT ON { FUNCTION | PROCEDURE | ROUTINE } name [ ( type [, ...] ) ] IS 'text';
```

`OR REPLACE` is accepted and changes nothing: a script says what must exist. `ALTER FUNCTION` is an error: change the `CREATE FUNCTION`.

Several functions can have the same name with other types of arguments: each one is an object, named with its types, such as `app.total(integer, date)`. `OUT` arguments are part of the name of a procedure, but not of the one of a function.

## What a build checks

| Language | What PGDT checks in the body | Severity |
|---|---|---|
| `sql` | The syntax. The tables, columns, functions and types that it uses. The result of the last statement ([PGDT2065](../diagnostics/PGDT2065.md)) | Error, because PostgreSQL refuses the function too |
| `plpgsql` | The syntax. The types of the variables | Error |
| | The tables, columns, functions and types that it uses | Warning, because PostgreSQL only looks for them during a call |
| Others | Nothing | |

See [what PGDT checks in functions](../guides/function-bodies.md) to get the most of it.

The languages `sql`, `plpgsql`, `c` and `internal` are known. Another one must come from a [referenced extension](../guides/extensions-and-catalogs.md) ([PGDT2060](../diagnostics/PGDT2060.md)).

A mistake in the body is shown at its place in the script.

### Names without a schema

A body finds `customer` with the search path of the **session that calls** the function, unless the function has its own. This is a common source of errors, and of attacks on `SECURITY DEFINER` functions. Two ways to be certain:

- write the schema: `app.customer`;
- or give the function its own: `SET search_path TO app, pg_temp`.

`BEGIN ATOMIC` and `RETURN` do not have this problem: PostgreSQL finds the names once, when it creates the function.

PGDT looks for the names in the search path of the function, or in the one of the [project](../guides/writing-definition-scripts.md) when it has none. With `"$user"` in the search path of the function, the schema depends on who calls: PGDT then reports nothing.

## What is compared

- **A body between quotes** is a text. PGDT compares it character by character, spaces and comments included. Only the ends of lines do not count: a script with Windows line endings gives the same function.
- **A body that is SQL** (`RETURN`, `BEGIN ATOMIC`) is compared by its meaning, [as the query of a view](views.md#what-is-compared).
- Default values are compared [as those of columns](tables.md).
- `COST`, `ROWS` and the other clauses have the value that PostgreSQL gives when the script says nothing.

## Changes

| Change | What a deployment does |
|---|---|
| New function | `CREATE FUNCTION`, after what it uses |
| Body, language, default value that is new or different | `CREATE OR REPLACE`. What uses the function stays |
| `IMMUTABLE`, `STRICT`, `SECURITY`, `COST`, `SET` and the like, alone | `ALTER FUNCTION` |
| Type of the result, name of an argument, default value that goes | The function is dropped and created again, with what uses it |
| Types or number of the arguments | It is another function: the new one is created. The old one is only in the target, and goes with [`dropObjectsNotInSource`](../guides/deploying.md#objects-that-only-the-target-has) |
| Comment | In place |

When a function is dropped and created again, PGDT finds what uses it. Views, checks and indexes are created again. A default value of a column is removed and set again, so the table keeps its rows. A generated column is computed again.

**A new argument with a default value** also makes another function. While the old one is there, a call such as `f(1)` can fail: PostgreSQL does not know which one it means (`function f(integer) is not unique`), or takes the old one. Drop the old one in a [pre-deployment script](../guides/deploying.md), or deploy with `dropObjectsNotInSource`.

**A new function with the same name** can fit the calls of others better: with `f(numeric)` in place, `f(integer)` takes the call `f(1)`. PGDT then sets the default values again, and creates the views, checks, indexes and generated columns that call it again.

PostgreSQL does not look into the bodies between quotes to know what a function uses. PGDT does it for `sql`, to create the functions in the right order.

**Functions that call each other** have no right order. PGDT then creates the first one with `check_function_bodies = off`: PostgreSQL accepts it without a look. The build has already looked. It does the same for a package of `pgdt extract`, whose functions come from a database and were never built.

A function that is dropped and created again keeps its [owner and its privileges](security.md), unless the project says something else.

## Not supported yet

- `%TYPE` for an argument or a result: PostgreSQL replaces it with the type when it creates the function, and forgets it. Write the type.
- `SET ... FROM CURRENT` ([PGDT1052](../diagnostics/PGDT1052.md)).
- What `EXECUTE` runs, in any language: PGDT does not read it.
- A call with values of the wrong type, such as `f('a')` when only `f(integer)` exists: the build accepts it, and PostgreSQL refuses it during the deployment.
- A function called as if it were a column of a value in parentheses: `(v).f`. Write `f(v)`. PGDT understands `t.f` for a row of the table `t`.
- Another result or other argument names for the `SUBTYPE_DIFF` function of a range that a table uses ([PGDT4004](../diagnostics/PGDT4004.md)). Give the function another name.
- Names in the body of a function in another language than `sql`, when you [rename something](../guides/renaming.md#what-to-look-at-yourself).
