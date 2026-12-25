# Views and materialized views

```sql
CREATE [ OR REPLACE ] [ RECURSIVE ] VIEW name [ ( column [, ...] ) ]
  [ WITH ( option [ = value ] [, ...] ) ]
  AS query
  [ WITH [ CASCADED | LOCAL ] CHECK OPTION ];
COMMENT ON VIEW name IS 'text';

CREATE MATERIALIZED VIEW [ IF NOT EXISTS ] name [ ( column [, ...] ) ]
  [ USING method ]
  [ WITH ( storage parameter = value [, ...] ) ]
  [ TABLESPACE name ]
  AS query
  [ WITH [ NO ] DATA ];
COMMENT ON MATERIALIZED VIEW name IS 'text';

COMMENT ON COLUMN view.column IS 'text';
```

The options of a view are `security_barrier`, `security_invoker` and `check_option`. `OR REPLACE` and `IF NOT EXISTS` are accepted and change nothing: a script says what must exist. `ALTER VIEW` is an error: change the `CREATE VIEW`.

A materialized view stores the result of its query, and can have [indexes](indexes.md). A view has none.

PGDT checks that:

- the tables, the views, the columns, the types and the functions that the query uses exist;
- a column without the name of its table is in one table only ([PGDT2035](../diagnostics/PGDT2035.md));
- each column of the view has its own name ([PGDT2040](../diagnostics/PGDT2040.md));
- the parts of a `UNION`, the lists of columns, `GROUP BY 2` and `ORDER BY 2` match the columns of the query.

It does not check types: `a + b` can still fail when you publish, if `a` is a number and `b` a date. See [what a build does not see](../limitations.md).

## Columns

`SELECT *` means the columns that the table has when you build. When a table gets a column, the view gets it too at the next deployment. PostgreSQL does not do this by itself.

PGDT finds the names and most of the types of the columns from the query. When the query uses something that nobody describes, such as a function of an extension without a [catalog](../guides/extensions-and-catalogs.md), the columns are not known, and nothing is checked about them.

## What is compared

PostgreSQL does not keep the text of a query. It keeps what the query means, and writes it in its own way: complete names, casts that you did not write, `= ANY (ARRAY[...])` instead of `IN`. PGDT compares the meaning of the two queries, so these are the same:

```sql
SELECT * FROM orders WHERE status IN ('new', 'paid')
SELECT id, status FROM app.orders o WHERE (status = ANY (ARRAY['new'::text, 'paid'::text]))
```

Sometimes PGDT cannot tell whether two queries are the same. It says that the difference is [unverifiable](../guides/comparing.md#what-pgdt-cannot-tell), and never that they are different. A deployment then does what is safe:

| | What a deployment does | Why |
|---|---|---|
| View | `CREATE OR REPLACE VIEW`, each time | It takes no time, and changes nothing if the query is the same |
| Materialized view | Nothing, with a warning | Computing it again can be long |

This happens with:

- the functions of the SQL standard for JSON (`JSON_OBJECT`, `JSON_VALUE`, `JSON_TABLE` and the like), and `xmltable`;
- constants that PostgreSQL writes in another way: `interval '1.5 days'`, `interval '3' day`, `'January 8, 2020'::date`, `'a'::tsquery`, `LIMIT '3'`;
- constants that depend on the moment, such as `'today'` and `'now'`. PostgreSQL keeps the moment when the view was created: use `current_date` or `now()`;
- `CASE` or `COALESCE` between columns of different types, such as `text` and `char(5)`;
- a function that nobody describes.

Write the constant as `pg_get_viewdef` shows it, here `'1 day 12:00:00'::interval`, and PGDT can tell again. When a materialized view really changed and PGDT cannot tell, drop it in a [pre-deployment script](../guides/deploying.md).

One change is not seen: `pg_typeof(a::integer)` instead of `pg_typeof(a)`, when `a` has a domain on `integer` as its type.

## Changes

| Change of a view | What a deployment does |
|---|---|
| New view | `CREATE VIEW`, after everything that it uses |
| Other query with the same columns, or with new ones at the end | `CREATE OR REPLACE VIEW`. What uses the view stays |
| Column that goes, or that has another name, type or place | The view is dropped and created again, with the views that use it |
| Options | `ALTER VIEW ... SET` or `RESET` |
| Comment of the view or of a column | In place |

| Change of a materialized view | What a deployment does |
|---|---|
| Other query or other columns | It is dropped and created again, with its indexes and the views that use it |
| Storage parameters, tablespace, access method | `ALTER MATERIALIZED VIEW`. A script that says no tablespace accepts any |
| `WITH NO DATA` | Nothing: it only counts when the view is created |
| Index | See [indexes](indexes.md#changes). `createIndexesConcurrently` works too |

**When the type of a column of a table changes**, PostgreSQL refuses the change while a view uses the column. PGDT drops these views, changes the column and creates the views again, in the right order.

A view has no rows, so nothing is lost. The rows of a materialized view are computed again when it is created. During this time nobody can read it, and in one transaction the locks stay until the end of the deployment. With [`populateMaterializedViews`](../reference/publish-profile.md) set to `false`, or `--populate-materialized-views=false`, it is created empty: nobody can read it until you run `REFRESH MATERIALIZED VIEW`.

A view that is dropped and created again belongs to the role that deploys, and loses its rights (`GRANT`): give them in a [post-deployment script](../guides/deploying.md).

## Renames

[`pgdt refactor rename`](../guides/renaming.md) changes the queries when a table or a column gets another name. The columns of a view do not change when the query names them with `AS`. Otherwise they get the new name too, in the scripts and in the database. PGDT refuses the rename ([PGDT3017](../diagnostics/PGDT3017.md)) of a column that a query names in `JOIN ... USING (column)`: write `ON` instead, or change the scripts yourself with `--no-propagate`.

## Not supported yet

- Temporary views, and `ALTER VIEW ... ALTER COLUMN ... SET DEFAULT`.
- `CREATE RULE` on a view, and triggers.
- `ALTER MATERIALIZED VIEW ... ALTER COLUMN ... SET STATISTICS`, `SET COMPRESSION`, `SET STORAGE` and `CLUSTER ON`: PGDT does not read them, and creating the view again loses them.
- Refreshing a materialized view that did not change: PGDT never does it.
- `COMMENT ON COLUMN` on a view whose columns are not known.
