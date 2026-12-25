---
status: accepted
---

# The columns of a view come from its query

A view has columns: others read them, comment them and index them. No script lists them with their types, and the database only gives them for the Target. [ADR 0001](0001-no-auxiliary-database-for-comparison.md) forbids asking a server, so PGDT must find them, and must compare two queries that PostgreSQL wrote differently.

- **`QueryAnalysis` reads a query as the server does**: tables, `WITH`, joins, `LATERAL`, stars, names of results, and types when it can. It never reports what it is not certain of. An output that it does not know is not complete, and nothing is checked against it.
- **The columns are children of the view**, of the same kind as those of a table. `ITemplateExpander` makes them, as for `CREATE TABLE ... (LIKE ...)`: a view needs the columns of what it reads before its own. The contract gets **`MustExpand`**, because a view without any table still has columns, and **`ExpansionContext`** also gives the catalog and the options.
- **Both sides are analysed in the same way**, the Source from the script and the Target from `pg_get_viewdef`. The types of columns that the catalog gives are only checked by tests.
- **`QueryCanonicalizer` writes both queries in one form** and `ExpressionNormalizer` compares the result. A column is the place of its table in the query and its name there. Aliases, except where a whole row becomes a value, the names of results and the order of redundant details do not count.
- **Two forms that differ are only different when all of both is understood.** Otherwise they are Unverifiable. A view is then replaced each time (`CanSetAgain`), which costs nothing. A materialized view stays as it is.
- **A view is only dropped when its columns say so**: `CREATE OR REPLACE VIEW` accepts another query and new columns at the end. Two texts that differ never drop anything.
- **After a rename, the query keeps its own names.** `RenamedNames.Before` is the Model before the rename: without it, nobody can say which column a name means. `FROM app.t` becomes `FROM app.u t(a, b)`, as PostgreSQL writes it.

## Considered options

- **Read the columns from the script only when they are listed.** `SELECT *` and views on views would not be checked, and this is where mistakes are.
- **Compare the texts after a few replacements.** PostgreSQL adds casts from the types and names from the tables: a text cannot tell them from a real change.
- **Say that a query is different when nothing proves that it is the same.** Each deployment would compute materialized views again for nothing.

## Consequences

- The corpus of the convergence tests measures this: at least 95% of about 260 queries must be proved equal, and none can be called different.
- `CREATE TABLE ... (LIKE a_view)` and the row types of views work with the same columns.
- Routines in SQL (step 14) and policies (step 15) can use the same analysis.
- A new syntax of `SELECT` needs work in the analysis and in the canonical form. Until then the query is Unverifiable, not wrong.
