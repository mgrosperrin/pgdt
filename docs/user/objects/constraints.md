# Constraints

A constraint is part of `CREATE TABLE`, after a column or on its own:

```sql
CREATE TABLE name (
  column type
    [ CONSTRAINT name ] { PRIMARY KEY | UNIQUE | CHECK ( condition ) | NOT NULL | REFERENCES table [ ( column ) ] [ foreign key options ] },
  [ CONSTRAINT name ] PRIMARY KEY ( column [, ...] [ WITHOUT OVERLAPS ] ) [ index options ],
  [ CONSTRAINT name ] UNIQUE [ NULLS NOT DISTINCT ] ( column [, ...] [ WITHOUT OVERLAPS ] ) [ index options ],
  [ CONSTRAINT name ] EXCLUDE [ USING method ] ( { column | ( expression ) } [ operator class ] WITH operator [, ...] ) [ index options ] [ WHERE ( condition ) ],
  [ CONSTRAINT name ] CHECK ( condition ) [ NO INHERIT ],
  [ CONSTRAINT name ] FOREIGN KEY ( column [, ...] [, PERIOD column ] ) REFERENCES table [ ( column [, ...] [, PERIOD column ] ) ] [ foreign key options ],
  [ CONSTRAINT name ] NOT NULL column
);
COMMENT ON CONSTRAINT name ON table IS 'text';
```

The foreign key options are `MATCH FULL`, `ON DELETE` and `ON UPDATE` with `NO ACTION`, `RESTRICT`, `CASCADE`, `SET NULL` or `SET DEFAULT`, and the columns to change after `SET NULL` or `SET DEFAULT`.

The index options are `INCLUDE ( column [, ...] )`, `WITH ( storage parameter = value [, ...] )` and `USING INDEX TABLESPACE name`, in this order. They mean the same as [for an index](indexes.md).

`DEFERRABLE` and `INITIALLY DEFERRED` are for all of them except `CHECK` and `NOT NULL`.

These need PostgreSQL 18: `NOT ENFORCED`, for checks and foreign keys; `WITHOUT OVERLAPS` and `PERIOD`; a `NOT NULL` with a name or on its own line.

`EXCLUDE` refuses two rows when all its comparisons are true. Two bookings of a room cannot overlap with `EXCLUDE USING gist (room WITH =, period WITH &&)`: the extension `btree_gist` lets `gist` compare simple values such as `room`.

`ALTER TABLE ... ADD CONSTRAINT` is an error ([PGDT1015](../diagnostics/PGDT1015.md)): write the constraint in the table. A foreign key can reference a table of any file, before or after, and two tables can reference each other.

PGDT checks that the columns and the table exist, that the referenced columns are a key, the functions and types of an expression, and that PostgreSQL can make an index for the type of a key.

## Names

A constraint without a name gets the one that PostgreSQL gives: `orders_pkey`, `orders_code_key`, `orders_price_check`, `orders_period_excl`, `orders_customer_id_fkey`. Long names are cut to 63 bytes, and a number is added when something else has the name.

**Prefer to write the names.** The generated ones change when you rename the table or a column. [`pgdt refactor rename`](../guides/renaming.md) records them too; otherwise the constraint is dropped and created again. PGDT says it once for each table ([PGDT1033](../diagnostics/PGDT1033.md)).

The name of a primary key, of a unique constraint or of an `EXCLUDE` is also the name of its index: no table, view, sequence or index of the schema can have it.

From PostgreSQL 18, `NOT NULL` is a constraint with a name. PGDT compares this name only when the script says one.

## Changes

| Change | What a deployment does | Data |
|---|---|---|
| New constraint | `ADD CONSTRAINT`. PostgreSQL reads the whole table, and the deployment stops and changes nothing if a row breaks it | |
| Constraint that is not in the source | `DROP CONSTRAINT`, also when you do not drop the tables that are not in the source | The rows stay |
| `DEFERRABLE` and `INITIALLY DEFERRED` of a foreign key | `ALTER CONSTRAINT` | |
| Constraint that the database has as `NOT VALID` | `VALIDATE CONSTRAINT`, at the end | |
| Storage parameters and tablespace of the index | `ALTER INDEX` | |
| Name of a `NOT NULL` | `RENAME CONSTRAINT`. When something else needs the name that a `NOT NULL` has, the `NOT NULL` first gets a generated one | |
| Type of a column that a check uses | The check is dropped, then created again after the change | |
| Anything else, a name included | The constraint is dropped and created again | |

**Foreign keys come last**: a deployment drops those that change before everything else, and creates them once all the tables are there. Two tables that reference each other are then not a problem.

A column that goes takes its constraints. A foreign key of another table to this column must go too, or the plan has an error ([PGDT4003](../diagnostics/PGDT4003.md)).

## Conditions

PostgreSQL does not keep the condition of a check as you write it: `code IN ('a', 'b')` becomes `code = ANY (ARRAY['a'::text, 'b'::text])`. PGDT knows most of these changes, and those of constants: `'2020-1-1'` becomes `'2020-01-01'::date`. When it cannot tell, you get a warning and nothing changes: see [what PGDT cannot tell](../guides/comparing.md#what-pgdt-cannot-tell).

## Not supported yet

- `COMMENT ON CONSTRAINT` for a `NOT NULL` is an error ([PGDT2003](../diagnostics/PGDT2003.md)), and only a warning in a database.
- A foreign key to a table that PGDT does not read, such as one of an extension, stays in the database as it is, with a warning.
- When an extension and PostgreSQL both have the operator of an `EXCLUDE`, and PGDT does not know the type of the expression, it uses the one of the extension. If this is wrong, name it: `WITH OPERATOR(pg_catalog.=)`.

`NOT VALID` has no meaning in a script: it says what to do with the rows of a table that exists.
