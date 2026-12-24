# Catalog packs

`src/PGDT.Catalogs` knows what exists in PostgreSQL and in its extensions, without a database. A **Catalog pack** is a JSON file with the objects of one PostgreSQL major version, or of one extension on one major version.

## Look a name up

Ask an `ICatalog`:

| You have | Use |
|---|---|
| A name as written in a script | `ResolveType`, `ResolveRelation`, `ResolveRoutines`, `ResolveOperators`, with the search path |
| A complete name | `FindTypes`, `FindRoutines`, `FindCasts`... |
| The name of a collation, a language, a role, a parameter... | `ResolveName`, or `Contains` for a complete name |

`CatalogPacks.PostgreSql(18)` loads a pack once. `CatalogPacks.Extension(18, "pg_trgm", schema)` loads one at each call, because the schema changes its names: keep the result. A `CompositeCatalog` puts several catalogs together.

**An answer is not only yes or no.** `IsAbsent` means that the name certainly means nothing: only then can it be an error. When `IsComplete` is `false`, or `Contains` gives `null`, something else could have the name, so report nothing. Kinds do not build the composite: `context.Services.Get<ICatalog>()` has PostgreSQL and the extensions of the project ([compiler.md](compiler.md#catalogs-from-elements)).

`Extensions` says which extension brings the items, or could bring a name that was not found. A resolver depends on it with `ProjectCatalog.Use`. Resolvers do not ask the service directly: `ProjectCatalog` adds the types of the project ([type.md](element-kinds/type.md#the-types-of-a-project-in-expressions)).

Things that surprise:

- **SQL names are not catalog names.** The parser already turns `integer` into `pg_catalog.int4`, but a user can also write `int4`. For a type written in text, use `SqlTypeNames.FromSql`; to show one, `ToDisplay`.
- **A call with one argument can be a conversion**, as `uuid('...')`. When there is a type of that name, no routine is certainly absent.
- **Casts are never certainly absent.** `pg_cast` does not have the conversions through text, of arrays or of domains. The default operator class of a type is not either: `varchar` uses the one of `text`.
- **`CALL` gives an argument for each output of a procedure**, unlike the call of a function: use `CallArguments`.
- **`serial` is not a type.** `SqlTypeNames.SerialBaseType` gives what is behind it.
- **A relation is also a type**, and its array too. They are not in the file: `CatalogPack` makes them from the relation.
- **Roles, tablespaces and collations** depend on the server. Only the names that every server has are in the pack; another one is unknown, not absent. The prefix `pg_` is reserved, so an unknown `pg_...` role is absent.
- **Parameters** with a dot belong to extensions or to applications: unknown. Their case does not matter.
- **`public`** is in the packs of PostgreSQL, because a new database has it.

## The format

One object per line, sorted, with default values left out, so that a difference between two versions is easy to read. A name without a schema is in `pg_catalog`. The schema `@` is the one where the user installs the extension, and `@cube` the one of another extension, `cube`. Loading a pack replaces them.

`CatalogPackReader` reads it by hand, because a command must not wait for the first use of `JsonSerializer`. When you add a member, change the record in `CatalogObjects.cs`, the reader and the extractor; a test compares every pack with what is written again. Change `CatalogPackFormat.Version` if an older reader would be wrong.

A pack takes about 30 ms to load, and 60 to 120 ms for the first one of a process, depending on the machine and on whether the code is compiled ahead of time. A test keeps it under 100 ms once the code is warm.

## Generate the packs again

Do it when a new minor version changes something, when a new major version is out, or when the format changes. Docker is needed; it takes less than a minute.

```bash
dotnet run --project tools/PGDT.CatalogGen -- src/PGDT.Catalogs/packs        # all versions
dotnet run --project tools/PGDT.CatalogGen -- src/PGDT.Catalogs/packs 18     # one
```

The result is the same, byte for byte, for the same images. The integration tests extract the packs of the official image again, not the one of pgvector, and fail when the server has something else: then generate them, and read the difference before you commit it.

`CatalogPackExtractor` does the work, on any `DbConnection`. It only reads. It takes the members of an extension from `pg_depend`, and never depends on the schemas, the settings or the locales of the server.

## Add an extension

All the extensions of the official `postgres` image are there. For another one:

1. **Check its licence**, below.
2. Add its image and its name to `images` in `tools/PGDT.CatalogGen/Program.cs`. The image needs one tag per major version.
3. Generate the packs, add its notice to `THIRD-PARTY-NOTICES.md`, and add it to the [user guide](../user/guides/extensions-and-catalogs.md).

## Licences

A pack has names, types and signatures, which describe an interface, and no code or documentation. They still come from the work of others, so PGDT takes no risk: **it ships a pack only if the licence of the extension lets it be copied under the MIT licence of PGDT, with a notice.**

- PostgreSQL, its contrib extensions and pgvector: PostgreSQL licence. Shipped.
- PostGIS: GPL. **Not shipped.** Its users make a pack from their own database.
