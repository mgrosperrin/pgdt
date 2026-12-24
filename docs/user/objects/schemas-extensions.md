# Schemas and extensions

## Schemas

```sql
CREATE SCHEMA [ IF NOT EXISTS ] name [ AUTHORIZATION role ];
CREATE SCHEMA [ IF NOT EXISTS ] AUTHORIZATION role;   -- the schema has the name of the role
COMMENT ON SCHEMA name IS 'text';
```

- **Owner.** Without `AUTHORIZATION`, the project says nothing about the owner, and PGDT accepts the one that the database has. The role must be a name: `CURRENT_USER` would depend on who publishes ([PGDT1018](../diagnostics/PGDT1018.md)).
- **`public`** always exists, so a project can use it without a statement. Write `CREATE SCHEMA public;` when the project should also manage it, for example to give it a comment.
- **Objects inside `CREATE SCHEMA`** are not accepted: write each one in its own statement ([PGDT1017](../diagnostics/PGDT1017.md)).
- An object in a schema that the project does not create is an error ([PGDT2005](../diagnostics/PGDT2005.md)).

## Extensions

```sql
CREATE EXTENSION [ IF NOT EXISTS ] name [ WITH ] [ SCHEMA schema ] [ VERSION version ] [ CASCADE ];
COMMENT ON EXTENSION name IS 'text';
```

The project must also refer to the extension, so that PGDT knows its objects: see [Extensions and catalogs](../guides/extensions-and-catalogs.md). The objects themselves are not part of the project.

- **Schema.** Without `SCHEMA`, the extension goes where PostgreSQL would put it: in the only schema that it accepts if there is one, otherwise in the first schema of the search path.
- **Version.** Without `VERSION`, PGDT accepts the version that the database has. With one that the catalog pack does not describe, you get a warning ([PGDT3002](../diagnostics/PGDT3002.md)).
- **`CASCADE`** also installs the extensions that this one needs, in the same schema. Without it, the project must create them ([PGDT3003](../diagnostics/PGDT3003.md)).
- **`plpgsql`** is in every database. A project does not need to create it or to refer to it.

## Not supported yet

- `ALTER SCHEMA ... OWNER TO`, `GRANT` and `REVOKE`: use `AUTHORIZATION` for the owner.
- The owner of a schema that exists already: a deployment does not change it.
