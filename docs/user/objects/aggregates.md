# Aggregates

```sql
CREATE [ OR REPLACE ] AGGREGATE name ( { * | [ argument [, ...] ] [ ORDER BY argument [, ...] ] } ) (
  SFUNC = function, STYPE = type [, SSPACE = number ] [, INITCOND = 'value' ]
  [, FINALFUNC = function ] [, FINALFUNC_EXTRA ] [, FINALFUNC_MODIFY = { READ_ONLY | SHAREABLE | READ_WRITE } ]
  [, COMBINEFUNC = function ] [, SERIALFUNC = function, DESERIALFUNC = function ]
  [, MSFUNC = function, MINVFUNC = function, MSTYPE = type [, MSSPACE = number ] [, MINITCOND = 'value' ] ]
  [, MFINALFUNC = function ] [, MFINALFUNC_EXTRA ] [, MFINALFUNC_MODIFY = { READ_ONLY | SHAREABLE | READ_WRITE } ]
  [, SORTOP = operator ] [, PARALLEL = { SAFE | RESTRICTED | UNSAFE } ] [, HYPOTHETICAL ]
);
COMMENT ON AGGREGATE name ( arguments ) IS 'text';
```

An aggregate makes one value from many rows, as `sum` does. `dotnet new pgdt-aggregate` makes an example.

- **An aggregate shares its names with functions.** Several can have one name with other arguments. [Privileges and owners](security.md) are those of a function: `GRANT EXECUTE ON FUNCTION app.total(integer) TO reader`.
- **PGDT finds the functions** that the aggregate names, from the types of its arguments and of its state, and creates them before it. A function that does not exist is an error ([PGDT2011](../diagnostics/PGDT2011.md)).
- **PGDT checks the options**, with the same rules as PostgreSQL ([PGDT1062](../diagnostics/PGDT1062.md)).

## Changes

| Change | What a deployment does |
|---|---|
| Comment | `COMMENT ON AGGREGATE` |
| A function, the state, a value at the start, `PARALLEL`, `SORTOP` and the other options | `CREATE OR REPLACE AGGREGATE`: what uses the aggregate stays |
| The type of the result, the names of the arguments, or their place before or after `ORDER BY` | PostgreSQL cannot replace such an aggregate. PGDT drops it with the views that use it, and creates all of them again |
| An aggregate that is only in the target | Nothing, unless you ask to [drop what is not in the source](../guides/deploying.md) |

## Not supported

- The old form without arguments after the name, with `BASETYPE`: write the arguments ([PGDT1021](../diagnostics/PGDT1021.md)).
- PGDT does not check that the functions give the types that the aggregate needs, nor that `INITCOND` is a value of the state. PostgreSQL does it: the deployment then fails without any change.
