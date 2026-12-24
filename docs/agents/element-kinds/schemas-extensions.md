# Schemas and extensions

Code: `src/PGDT.Elements/Schemas` and `Extensions`. For users: [schemas-extensions.md](../../user/objects/schemas-extensions.md).

## Decisions

- **`public` belongs to the project only if a script creates it.** A reference to it is always valid. Comparison and deployment must not drop it, nor change its comment or owner, when the project does not have it.
- **A duplicate is an error, even with `IF NOT EXISTS`.** PostgreSQL would skip the second statement, so its result would depend on the order.
- **The owner is `OwnerFacet.Owner`**, unmanaged when absent. The facet covers schemas only. The step for security extends it and reads `ALTER ... OWNER TO`.
- **`SchemaMembership` is a facet of every top-level kind.** An element whose name has two parts depends on the schema that it starts with. The facet adds this dependency and reports an unknown schema (PGDT2005) or a reserved one (PGDT2007), so no kind has to.
- **Schema of an extension**: the clause `SCHEMA`, else the one that its pack fixes, else the first of the search path. With `CASCADE`, a fixed schema wins over the clause, as in PostgreSQL. The schema that an extension insists on is an implicit element, because `CREATE EXTENSION` creates it.
- **`CASCADE`** gives implicit elements for the missing extensions (`ImpliedBy`), which are not deployed by themselves. A project can also define them, and comment them.
- **A version that the pack does not have is a warning**, where PostgreSQL has an error: PGDT cannot know which versions the server offers.
- **An extension without a pack** is an error (PGDT3001). Its names are then unknown, not absent, so that one mistake gives one error.

- **A new schema has its owner in `CREATE SCHEMA`.** The owner of an existing one does not change until the step for security: `OwnerFacet` plans nothing.
- **A default comment is written when PostgreSQL would not give it**: a schema `public` that a deployment creates gets the one of a new database.
- **An extension that changes version** uses `ALTER EXTENSION ... UPDATE TO`, even to an older version: PostgreSQL knows whether a path exists. One that cannot move to another schema fails the deployment, with the words of PostgreSQL.

## For the next steps

- Reading a database (step 07): the extension `plpgsql` and the schema `public` are in every database. An extension gets its comment from its control file: this is not a difference with a project that says nothing.
- `ExtensionKind.InstallsRequired` says how to write the statement, and is not compared.

## Tests

`SchemaAndExtensionOracleTests` runs each script on PostgreSQL and in PGDT, in three lists: both accept, both refuse, and PGDT alone refuses on purpose. Copy this shape for a new kind.
