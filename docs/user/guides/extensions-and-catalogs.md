# Extensions and catalogs

PGDT checks your scripts without a database. To know that `now()` or `gin_trgm_ops` exist, it uses **Catalog packs**: lists of the objects of PostgreSQL and of its extensions, for each major version from 15 to 19.

## What is built in

- PostgreSQL itself.
- The extensions of the official PostgreSQL distribution, except the languages PL/Perl, PL/Python and PL/Tcl and their transforms: `btree_gist`, `citext`, `hstore`, `ltree`, `pg_stat_statements`, `pg_trgm`, `pgcrypto`, `postgres_fdw`, `unaccent` and `uuid-ossp`.
- `vector` (pgvector).

An extension is known by the name that you write in `CREATE EXTENSION`. A project must also refer to the extensions that it uses, except `plpgsql`:

```xml
<ItemGroup>
  <ExtensionReference Include="pg_trgm" />
</ItemGroup>
```

## Other extensions

PGDT does not have a pack for the others, such as PostGIS, whose licence is not compatible with the one of PGDT. You can make one from a database where the extension is installed. A new database is best, and its version of PostgreSQL must be the one of the project:

```
pgdt catalog extract --connection "Host=localhost;Database=gis;Username=me" --extension postgis --output-file packs/postgis.json
```

PGDT only reads the database. Keep the file with the project, which says where it is:

```xml
<ExtensionReference Include="postgis" Pack="packs/postgis.json" />
```

A project that creates an extension without a reference to its pack has an error ([PGDT3001](../diagnostics/PGDT3001.md)). PGDT then says nothing about the names that it does not know, because they may come from the extension.

## What PGDT cannot know

Some objects depend on your server: roles, tablespaces, the collations of the operating system, and the parameters of your application, such as `app.user_id`. PGDT accepts these names as they are.
