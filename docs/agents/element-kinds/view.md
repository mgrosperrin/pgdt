# Views and materialized views

Code: `src/PGDT.Elements/Views` for the kinds, `src/PGDT.Elements/Queries` for what a query means. For users: [views.md](../../user/objects/views.md). Decisions: [ADR 0017](../../adr/0017-columns-of-views-come-from-their-query.md).

## The two kinds

- `ViewKind` and `MaterializedViewKind` share `ViewDefinition`: the query, the columns, `HasOtherColumns` and the comparison. They share the names of tables (`TableKind.RelationScope`) and are also types.
- **The query of the Model is resolved**: complete names, stars written as columns. `ViewDefinition.ColumnNames` is only there when the columns are not known (`HasUnknownColumns`); otherwise the children say the names.
- **`ColumnKind` has views as parents.** Their type is not compared: when the queries are the same, the type follows from the tables. `ColumnKind.Plan` only does the comment.
- **`HasOtherColumns` decides on a drop**, from the names and, when the query changes, the types. A type that is not known does not count.
- Indexes of a materialized view use `IndexKind` as those of a table do. Storage parameters are those of `heap` in `StorageParameters`.
- `HasNoData` is only for the creation. Nobody compares it.

## From the text to the meaning

| Class | What it does |
|---|---|
| `QueryAnalysis` | Finds what each table, column and star of a query means (`Items`, `Uses`, `Stars`, `Merged`), the output of each `SELECT`, and the problems (PGDT2035 to PGDT2047). `IsCertain` is false when something is not known |
| `QuerySources` | Gives the analysis what it needs of a compilation or of a Model: relations, types, catalog |
| `QueryResolver` | Writes the complete names and the stars in the query, adds the dependencies |
| `QueryCanonicalizer` | Writes the query in one form, only to compare it |
| `QueryComparison` | Compares two canonical forms. Different becomes Unverifiable when one side is not certain |
| `QueryNames` | Writes new names in a query after a rename, and keeps the aliases |

The analysis does not change the tree, and its keys are nodes of this tree: analyse again after you change it.

## The canonical form

- A column is `r3.name`: the third table of the query, and the name of the column in this table. An alias never counts.
- `USING` and `NATURAL` become the pairs of columns that they compare.
- `ORDER BY` and `GROUP BY` say the expression, or the number of the column after a `UNION`. A key that comes twice is there once.
- A query of `WITH` is `w1`: its name does not count either.
- `SELECT * FROM (VALUES ...)`, which PostgreSQL writes, is `VALUES ...`.
- Constants get the type that the server gives them: the column of a `UNION`, or `text`.
- **A whole row** (`to_json(s)`) is `r1.*(a, b)`, with the names of its columns, because the result has them. A table and a composite type have the names of their type, whatever the aliases say, so they are `r1.*`. `count(s)` and `s IS NULL` do not see the names.
- `GROUPING SETS` is simplified as the server does, and `f(VARIADIC ARRAY[a, b])` is `f(a, b)`.
- The rest is `ExpressionNormalizer` ([comparison.md](../comparison.md)), with the types of the columns: casts that PostgreSQL adds (`AddedCasts`), operators, `IN`, `BETWEEN`.

When two forms differ, `ExpressionNormalizer.ContentOf` says whether it is certain: another column, function or constant, another sort of join, `DISTINCT`, the direction of a sort, `AND` instead of `OR`. PostgreSQL keeps all of these. A new clause of `SELECT` goes to `Clauses`, otherwise a change of it is only Unverifiable, and a materialized view would keep its old query.

## When a query of the corpus fails

1. Add the query to `tests/PGDT.Convergence.Tests/Views/queries.sql`. `-- 17+` before it means that it needs PostgreSQL 17.
2. Run `ViewCorpusTests`. It says what PostgreSQL wrote and the two canonical forms. It also compares the names and the types of the columns with the catalog.
3. A wrong name or type of a column: correct `QueryAnalysis`. A form that differs: `QueryCanonicalizer` for tables and columns, `SqlTree` or `AddedCasts` for expressions.
4. When only a server can tell, make the query Unverifiable: set `IsCertain` to false. Never accept "different" for the same query.

## Traps

- **`pg_get_viewdef` writes names with the search path of the session.** The reader empties it, so every name is complete.
- **An operator has no schema in the text of a script.** With `citext` out of the search path, `name = 'x'` compares two `text`, in PostgreSQL too.
- The type of a constant without a cast in the output is `text`, but `unknown` inside an expression.
- PostgreSQL adds names to the columns of a table after a rename: `FROM app.t t(a, b)`. The analysis uses these names.
- A recursive view has a `WITH RECURSIVE` with its own name, which is not the view.
- **A star can only be written with names that mean one column.** `QueryResolver` writes `a.id, b.id`, or keeps the star when a subquery has the same name twice.
- **Columns of domains** are values of the type under the domain for `AddedCasts`. Only the types of the columns of the view tell `a::integer` from `a`: `ViewDefinition` compares these first.
- **The deployed text comes from `Deparse`**, and not from the script. When the library writes something wrong, the comparison cannot see it, because both sides go through it. `ViewCorpusTests` therefore also compares what a publish creates with what the script creates.
- JSON functions of the standard (`JSON_OBJECT`, `JSON_VALUE`) come back with clauses that PostgreSQL chooses: they are Unverifiable.

## Tests

`ViewOracleTests` compares what PGDT and the servers accept. The cases and the mutations of the convergence harness start with `view-` and `materialized-`. `QueryTests` has the columns of a query, and pairs of queries that must be different: a false "equal" is the worst mistake, because nobody sees it. `ViewTests` has what a deployment keeps. `RenameTests` has views on everything that it renames.
