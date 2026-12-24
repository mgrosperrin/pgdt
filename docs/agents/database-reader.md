# Database reader

`PGDT.Database` reads a live database into a Model of the same shape as the compiler makes. `DatabaseReader.ReadAsync` is the only entry point; `DatabaseConnection` knows how to reach a server and hides secrets.

## What the framework does

1. Opens one `REPEATABLE READ READ ONLY` transaction with an empty `search_path` and a `statement_timeout` (5 minutes, or `Command Timeout`).
2. First round trip: the schemas to read, and what belongs to extensions.
3. Second round trip: every query of every kind for this version of the server, parents before children and facets last, then `pg_depend`. **The number of queries never depends on the number of objects.**
4. Turns `pg_depend` into dependencies.
5. Reports with PGDT0014 the objects of the schemas, and those without a schema (`ObjectsWithoutSchema`), that no kind has read, by type. The warning goes away by itself when a kind reads them.

## Write a reader for a kind

Implement `ICatalogReader` with a list of `CatalogQuery`, whose SQL is a file next to the class:

```csharp
public ImmutableArray<CatalogQuery> Queries { get; } =
[
    CatalogQuery.FromFile(typeof(SequenceKind), "sequences.sql", (row, context) =>
        context.Define(IdOf(row.GetString(2), row.GetString(3)), new(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1)))
            .Set(Increment, row.GetInt64(4))),
];
```

Rules for the SQL:

- **The first two columns are the address of the object**: `'pg_catalog.pg_class'::pg_catalog.regclass::pg_catalog.oid, c.oid`. The framework drops the rows about members of an extension: never write this condition.
- **`$1` is the array of oids of the schemas to read**: `WHERE c.relnamespace = ANY ($1)`. System and temporary schemas are not in it. A query that does not need it can ignore it.
- Qualify everything with `pg_catalog`, functions and types included.
- One query for all objects. Never a query for each object, nor a function that runs one for each row of a large table if a join can do it.
- Do not sort: the Model does.
- When a version needs another text, write two files and give `minimumVersion` / `maximumVersion`. Do not test the version in SQL: a column that does not exist is an error even in a branch that is not taken.
- A default that PostgreSQL adds by itself, and that no script says, becomes `NULL` in the query when it cannot be changed. When someone can change it or remove it, give the real value, and a property that tells whether someone chose it, which the comparison uses: see `SchemaKind.HasOwnComment` for the comments of `public` and of extensions.

Rules for `ReadRow`:

- `context.Define` and `context.DefineChild` register the address of the element. This is the `OidMap` of the plan. A child looks for its parent with `context.Find(address)`: when it is `null`, the parent is not read, so skip the row.
- Give a column the address of its table with `SubId = attnum`.
- What the Model cannot say, such as an invalid index, goes to `context.Diagnostics`.

## Dependencies

You do not write them. An edge of `pg_depend` becomes a dependency when both ends lead to an element. An end leads to:

1. The element at this address, with its column, then without it.
2. Else, the object that it is a part of (`deptype` `i`): the view of a rule, the table of a row type, the element of an array type. A default value leads to its column.
3. Else, the extension that it belongs to (`deptype` `e`).

`deptype` `a` gives `DependencyKind.Automatic`, `n` gives `Normal`. A dependency between an element and its own part is dropped. An edge to an object in a schema that is not read is dropped too.

The project and the database can disagree without being different: a script with `CREATE EXTENSION a CASCADE` says that `b` exists because of `a`, and the database that `a` needs `b`.

## Snapshot

Queries on the catalogs see the snapshot. Functions such as `pg_get_viewdef`, `pg_get_expr`, `pg_get_userbyid` and `pg_identify_object` do not: they read the catalogs as they are now, as with `pg_dump`. They return `NULL` or fail when the object disappeared in between. Handle `NULL`.

## Test

`tests/PGDT.Database.Tests` tests the framework, with toy kinds for children. A kind tests its reader where it lives: run a script on a server, read it, and compare with the Model that the compiler makes from the same script.
