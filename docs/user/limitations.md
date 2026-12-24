# Limitations

What PGDT does not handle. This page grows with each feature.

## Objects

Projects can contain [schemas and extensions](objects/schemas-extensions.md). Statements about other objects are errors ([PGDT1016](diagnostics/PGDT1016.md)) until PGDT supports them.

## SQL syntax

PGDT reads SQL with the grammar of PostgreSQL 18, whatever the version of your database.

- **PostgreSQL 15, 16 and 17**: their syntax is accepted. A name that became a reserved word in a later version needs quotes: write `"system_user"` for a column that PostgreSQL 15 lets you call `system_user`.
- **PostgreSQL 19**: syntax that is new in this version is a syntax error in PGDT, for example `CREATE PUBLICATION ... FOR ALL SEQUENCES`. The rest works. This will change when the parser that PGDT uses, [libpg_query](https://github.com/pganalyze/libpg_query), supports PostgreSQL 19.
- **PL/pgSQL**: PGDT cannot analyse some valid routines, such as those with about 20 nested blocks or more. It never reports them as errors.
- **psql commands**, such as `\connect` or `\i`, are not SQL and are not accepted.
- **Encoding**: files are UTF-8, or UTF-16 with a byte order mark.
