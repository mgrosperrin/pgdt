# Limitations

What PGDT does not handle. This page grows with each feature.

## Objects

Projects can contain [schemas and extensions](objects/schemas-extensions.md), [types and domains](objects/types.md), [sequences](objects/sequences.md) and [tables](objects/tables.md) with their [constraints](objects/constraints.md), [indexes](objects/indexes.md) and [partitions](objects/partitioning.md), [views](objects/views.md), [functions and procedures](objects/routines.md), and [triggers](objects/triggers.md). Statements about other objects are errors ([PGDT1016](diagnostics/PGDT1016.md)) until PGDT supports them.

PGDT finds most errors of a project, but only PostgreSQL finds them all. A build does not see:

- an operator that does not exist for its types, such as the comparison of an enumeration with `'a'::text`, or of a domain on an enumeration with a value of this enumeration;
- some mistakes in a [function in `plpgsql`](guides/function-bodies.md#what-pgdt-does-not-see-in-plpgsql), such as those in the text that `EXECUTE` runs;
- a value that an enumeration does not have when it is inside an array: `'{unknown}'::status[]`;
- a text that its type refuses, such as `DEFAULT 'abc'` for an integer;
- a value of a storage parameter that is out of its limits, such as `fillfactor = 5`;
- a column that is neither in `GROUP BY` nor in an aggregate function, and types that do not go together in the query of a view;
- in the query of a view, a collation, a window (`OVER w`), a named argument (`round(f => 1)`) or an attribute of a composite type that does not exist; `FOR UPDATE OF` with a table that is not in the query; a subquery with two columns where one value is expected.

## Reading a database

`pgdt extract` and `pgdt compare` warn about the objects that they do not read ([PGDT0014](diagnostics/PGDT0014.md)). They say nothing about:

- the rights (`GRANT`) and the settings of each object;
- roles, tablespaces and the settings of the database, which are not part of its structure;
- large objects, which are data;
- objects without a schema, such as publications, when you choose schemas with `--include-schemas`.

## Comparing

- The comment of a multirange and the name of the `NOT NULL` of a domain are not read.
- The owner of a schema is read, but not compared yet.
- The query of a view that uses JSON functions of the SQL standard, `xmltable`, or an interval such as `'1.5 days'`, is often [unverifiable](objects/views.md#what-is-compared).
- The collation of a column of a view is not compared.
- Two bounds of partitions with dates written in an unusual way are [unverifiable](objects/partitioning.md#not-supported-yet).
- When someone removed the comment that PostgreSQL gives to `public` or to an extension, a comparison with a project that has the object but does not mention this comment does not show it.
- PGDT cannot always tell whether two expressions mean the same: see [what PGDT cannot tell](guides/comparing.md#what-pgdt-cannot-tell).
- A constant of the type `timestamp with time zone` without a time zone is read in the one of the session. When the target has another time zone than the one in use when the constraint was made, PGDT makes the constraint again.

## Deploying

- PostgreSQL cannot move a column or an attribute: a new one goes at the end.
- An index of a partitioned table stops those who write until it is built, and [attaching a partition](objects/partitioning.md#changes) reads all its rows.
- The rows of a table never move by themselves into its new partitions: see [changes of partitions](objects/partitioning.md#changes).
- PostgreSQL refuses to change the type of a column when another table has a column with the rows of this table as its type.
- New values of an enumeration stay when the rest of the deployment fails: see [new values of an enumeration](objects/types.md#new-values-of-an-enumeration).
- A type that is [replaced](objects/types.md#types-that-are-replaced) loses its rights (`GRANT`) and belongs to the role that deploys.
- Nothing stops two publishes to the same database at the same moment.
- A deployment creates a schema with the owner of the source, but does not change the owner of a schema that exists.
- When the source is a database, the roles that own its new schemas must exist in the target.
- Renames are not detected: record them with [`pgdt refactor rename`](guides/renaming.md). Otherwise an object, an attribute or a value of an enumeration with a new name is a new one, and the old one is only in the target.
- `pgdt publish --dry-run` cannot try a step that PostgreSQL refuses in a transaction, or a script with `COMMIT`.
- A function that is [dropped and created again](objects/routines.md#changes) loses its rights (`GRANT`) and belongs to the role that deploys.
- A view that is [created again](objects/views.md#changes) loses its rights (`GRANT`) and belongs to the role that deploys.
- A function that an index, a generated column or a materialized view calls needs the schema in its names, or its own search path: the one of the session is empty during a deployment, and since PostgreSQL 17 each time that an index is built or a materialized view is refreshed. PGDT does not check it.
- Creating an index again loses what [PGDT does not read](objects/indexes.md#not-supported-yet), such as `CLUSTER`.
- With a type of an extension that has its own operators, such as `citext`, `IS DISTINCT FROM`, `NULLIF` and `CASE a WHEN b` have no place for the schema of an operator. PGDT refuses them with [PGDT2030](diagnostics/PGDT2030.md), which says how to write them.
- Some functions of extensions look for others with the search path, and a deployment has an empty one: in an expression, `earth_distance` and `earth_box` of `earthdistance` can fail with PostgreSQL 15, and `unaccent('unaccent', text)` needs the schema in the name of its dictionary, such as `'public.unaccent'`.

## SQL syntax

PGDT reads SQL with the grammar of PostgreSQL 18, whatever the version of your database.

- **PostgreSQL 15, 16 and 17**: their syntax is accepted. A name that became a reserved word in a later version needs quotes: write `"system_user"` for a column that PostgreSQL 15 lets you call `system_user`.
- **PostgreSQL 19**: syntax that is new in this version is a syntax error in PGDT, for example `CREATE PUBLICATION ... FOR ALL SEQUENCES`. The rest works. This will change when the parser that PGDT uses, [libpg_query](https://github.com/pganalyze/libpg_query), supports PostgreSQL 19.
- **PL/pgSQL**: PGDT cannot analyse some valid routines, such as those with about 20 nested blocks or more. It never reports them as errors.
- **psql commands**, such as `\connect` or `\i`, are not SQL and are not accepted.
- **Encoding**: files are UTF-8, or UTF-16 with a byte order mark.
