# Tables

```sql
CREATE [ UNLOGGED ] TABLE [ IF NOT EXISTS ] name (
  { column type
      [ STORAGE { PLAIN | EXTERNAL | EXTENDED | MAIN | DEFAULT } ] [ COMPRESSION method ]
      [ COLLATE collation ]
      [ NOT NULL | NULL ]
      [ DEFAULT expression
      | GENERATED { ALWAYS | BY DEFAULT } AS IDENTITY [ ( sequence options ) ]
      | GENERATED ALWAYS AS ( expression ) [ STORED | VIRTUAL ] ]
      [ constraint ... ]
  | constraint
  | LIKE table [ { INCLUDING | EXCLUDING } part ... ] }
  [, ...]
)
  [ INHERITS ( table [, ...] ) ]
  [ PARTITION BY ... ]
  [ USING method ]
  [ WITH ( storage parameter = value [, ...] ) ]
  [ TABLESPACE name ];
ALTER TABLE [ ONLY ] name ALTER COLUMN column SET STATISTICS number;
ALTER TABLE name REPLICA IDENTITY { DEFAULT | FULL | NOTHING | USING INDEX index };
COMMENT ON TABLE name IS 'text';
COMMENT ON COLUMN table.column IS 'text';
```

The constraints, such as `PRIMARY KEY`, have [their own page](constraints.md), and [indexes](indexes.md) too. `VIRTUAL` needs PostgreSQL 18. A table is written in one statement: `ALTER TABLE ... ADD COLUMN` is an error ([PGDT1015](../diagnostics/PGDT1015.md)). `SET STATISTICS` and `REPLICA IDENTITY` are the exceptions, because `CREATE TABLE` cannot say them. `SET STATISTICS` also counts for the partitions of the table and for the tables that inherit from it, unless they have their own number or you write `ALTER TABLE ONLY`.

[Partitions and `INHERITS`](partitioning.md) have their own page.

PGDT checks the types, the columns, the collations and the functions of the expressions: a name that does not exist is an error.

## Order of the columns

PostgreSQL cannot move a column, so **the order of the columns is never a difference**. A new column goes at the end of a table that exists, wherever it is in the script. Name the columns in your `INSERT` statements and in your queries.

## `serial` columns

`id serial` is an `integer` column that refuses NULL, with a sequence that belongs to it and a default value that uses this sequence. PGDT and PostgreSQL both see these three things, so a script with `serial` is equal to a database where they were written one by one. When the sequence has another name in the database, because someone renamed the table, PGDT renames it, and it keeps its value.

The sequence has the name that PostgreSQL gives: the table, the column and `seq`, as in `orders_id_seq`. Long names are cut to 63 bytes, and a number is added when something else has the name. When another object of the project has it, wherever it is in the scripts, the sequence is the one that gets the number.

For a new table, prefer `GENERATED ALWAYS AS IDENTITY`: it is the SQL standard, and nobody can change the sequence by mistake.

## Copies

`LIKE` copies the columns of another table when the project is built, and the link is then forgotten, as in PostgreSQL. The package has the copy, and a change of the first table changes the copies too at the next deployment.

The names, the types, the collations and `NOT NULL` are always copied. The parts are `COMMENTS`, `CONSTRAINTS` (the checks), `DEFAULTS`, `GENERATED`, `IDENTITY`, `INDEXES` (the primary key, the unique constraints, `EXCLUDE` and the [indexes](indexes.md)), and `ALL`. Foreign keys are never copied. With `DEFAULTS`, the copy of a `serial` column uses the sequence of the first table: prefer an identity column.

## Storage

| Clause | What PGDT compares |
|---|---|
| `UNLOGGED` | Always. PostgreSQL does not protect these rows: the table is empty after a crash. A normal table cannot have a foreign key to it ([PGDT2058](../diagnostics/PGDT2058.md)) |
| `WITH` | Each parameter by its name. One that the script does not have goes back to its usual value. A name that PostgreSQL does not have is an error ([PGDT1035](../diagnostics/PGDT1035.md)); a value out of its limits is only refused by the server |
| `TABLESPACE` | Only when the script has it. The tablespace must exist: PGDT does not create it |
| `USING` | Always. `heap` when the script says nothing |
| `STORAGE`, `COMPRESSION`, `SET STATISTICS` | Always. The usual one when the script says nothing |
| `REPLICA IDENTITY` | Always. `DEFAULT` when the script says nothing |

## Changes

| Change | What a deployment does | Data |
|---|---|---|
| New column | `ADD COLUMN`. Each row gets the default value; when it is not a constant, PostgreSQL writes the table again | |
| New column that refuses NULL and has no default value | The same | Blocked if the table has rows |
| Column that is not in the source | `DROP COLUMN` | **Blocked if it has values** |
| Type that has room for all the old values, such as `integer` to `bigint` or `varchar(10)` to `varchar(50)` | `ALTER COLUMN ... TYPE` | |
| Any other type | `ALTER COLUMN ... TYPE ... USING`, with the conversion of PostgreSQL, or through `text` when there is none | **Blocked if the column has values** |
| A single value to an array, or an array to a single value | `ALTER COLUMN ... TYPE`, and the column is empty: nobody but you knows how to convert it. Do it in a pre-deployment script | **Blocked if the column has values** |
| Refuse NULL | `SET NOT NULL` | Blocked if a row has no value |
| Default value, comment, `NULL` accepted | In place | |
| Identity: added, changed or removed | In place. A new identity starts at its first value, not after the values of the table | |
| Expression of a generated column | `SET EXPRESSION` from PostgreSQL 17. Before, the column is dropped and added, at the end of the table | Computed again |
| `STORED` to `VIRTUAL` or the reverse, a normal column that becomes generated | The column is dropped and added | Blocked if a normal column has values |
| Generated column that becomes normal | `DROP EXPRESSION`: the values stay. A `VIRTUAL` one has none, and is dropped and added | |
| `UNLOGGED` | `SET UNLOGGED` or `SET LOGGED`: PostgreSQL writes all the rows again, and nobody can use the table in the meantime | |
| `USING`, `TABLESPACE` | `SET ACCESS METHOD`, `SET TABLESPACE`: the same | |
| `WITH`, `STORAGE`, `COMPRESSION`, `SET STATISTICS`, `REPLICA IDENTITY` | In place. `STORAGE` and `COMPRESSION` only count for the values that are written later | |
| Table that is only in the target | Nothing, unless you ask to [drop what is not in the source](../guides/deploying.md) | **Blocked if it has rows** |

*Blocked* means that the deployment stops before it changes anything: see [data loss](../guides/deploying.md). Correct the data in a pre-deployment script, or accept the loss.

A column that goes takes the sequence that belongs to it.

## Not supported yet

In a script, these are errors ([PGDT1021](../diagnostics/PGDT1021.md)). In a database, you get a warning ([PGDT0014](../diagnostics/PGDT0014.md), [PGDT0018](../diagnostics/PGDT0018.md)):

- typed tables (`CREATE TABLE ... OF type`);
- row level security, options of a column (`SET (n_distinct = ...)`) and the comment of a `NOT NULL`.
