# Writing definition scripts

A definition script is a `.sql` file of a project. It describes the objects that the database should have, as if it were empty. PGDT compares this description with a real database and finds what to create, change or drop.

```sql
CREATE SCHEMA app AUTHORIZATION app_owner;

COMMENT ON SCHEMA app IS 'The shop';

CREATE EXTENSION pg_trgm SCHEMA app;
```

## What a script contains

- **`CREATE` statements**, complete: a table with all its columns and constraints.
- **`COMMENT ON`**.
- What `CREATE` cannot say: `GRANT`, `REVOKE`, `ALTER DEFAULT PRIVILEGES`, `ALTER ... OWNER TO`, and a few other forms of `ALTER`, which the page of each object lists.

`IF NOT EXISTS` and `OR REPLACE` are accepted and change nothing.

This version supports schemas and extensions only. Any other object is an error ([PGDT1016](../diagnostics/PGDT1016.md)), so that nothing is left out silently.

## The order does not matter

Neither the order of files nor the order of statements changes the result. A comment can come before its object, in another file. Organize the files as you like: one object in each file is easy to review.

It follows that a script never says "the last one wins":

- an object is defined once ([PGDT2002](../diagnostics/PGDT2002.md)), even with `IF NOT EXISTS`;
- two statements cannot disagree about it ([PGDT2004](../diagnostics/PGDT2004.md)).

## Names and the search path

A project has a search path, `public` by default, for all its files.

- An object **created** without a schema goes to the first schema of the path.
- A name **used** without a schema is looked for in `pg_catalog`, then in each schema of the path, as PostgreSQL does.

`SET search_path` is an error ([PGDT1011](../diagnostics/PGDT1011.md)). Names with their schema are the clearest, and mean the same thing in every tool.

As in PostgreSQL, names without quotes are in lowercase: `Customer` is `customer`, and `"Customer"` is another name.

## What is not accepted, and where it goes

| Statement | Do this instead |
|---|---|
| `DROP` | Remove the `CREATE` statement |
| `ALTER TABLE ... ADD`, `ALTER TYPE`, `ALTER VIEW`... | Change the `CREATE` statement |
| `RENAME`, `SET SCHEMA` | Write the new name in `CREATE`, and record the rename in the refactorlog (*not available yet*) |
| `INSERT`, `UPDATE`, `DELETE`, `COPY`, `SELECT`, `CALL`, `DO` | A script that runs before or after the deployment (*not available yet*) |
| `CREATE TABLE ... AS`, `SELECT INTO` | `CREATE TABLE` with its columns |
| `CREATE ROLE`, `CREATE DATABASE`, `CREATE TABLESPACE` | Outside the project: they belong to the server |
| `BEGIN`, `COMMIT` | Remove them: the deployment chooses its transactions |
| `SET` | Ignored, with a warning |
| `\connect`, `\i` and other psql commands | Remove them |

## Starting from pg_dump

A file made with `pg_dump --schema-only` needs a few changes: remove the `SET` and `SELECT pg_catalog.set_config` lines at its start, and put in `CREATE TABLE` what the export adds later with `ALTER TABLE`. PGDT will import a database by itself in a later version.
