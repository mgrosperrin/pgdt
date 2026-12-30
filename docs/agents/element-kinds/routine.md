# Functions and procedures

Code: `src/PGDT.Elements/Routines`. For users: [routines.md](../../user/objects/routines.md). Decisions: [ADR 0019](../../adr/0019-function-bodies-keep-their-text.md).

## The kinds

- `FunctionKind` and `ProcedureKind` only differ by their word and by what `RoutineBinder` accepts. Both extend `RoutineKind`. They share the set of names `RoutineDefinition.Scope`: PostgreSQL refuses a function and a procedure with the same name and arguments (PGDT2002).
- **The signature has the types of the input arguments only** (`IN`, `INOUT`, `VARIADIC`), without their length, for procedures too: `DROP PROCEDURE p(int)` finds `p(IN int, OUT int)` from PostgreSQL 15 to 19. `ResolveSignature` writes the complete name of each type.
- A reference in a statement, such as `COMMENT ON FUNCTION f`, can leave the arguments out when only one function has the name.
- `RETURNS TABLE` gives arguments with the mode `table`. `returns` is then the type of the row, as PostgreSQL stores it: the type of the column when there is one, otherwise `record`.
- `COST` and `ROWS` are only there when they are not those that PostgreSQL gives.
- A row of a table is a type: `f(r t)` depends on the table, and so does `RETURNS SETOF t`.

## Bodies

| Property | What it has | Compared |
|---|---|---|
| `Body` | The text between quotes, with `\n` at the end of lines | Yes |
| `SqlBody` | `RETURN` or `BEGIN ATOMIC`, resolved | By its meaning (`RoutineComparison`) |
| `ResolvedBody` | What a text in `sql` means, only when it is certain. Renames use it | No |
| `IsBodyUnread` | The body comes from a database: `extract` does not analyse it, so its order and its search path are unknown, and it is created with `check_function_bodies = off` | No |
| `BodySearchPath` | The search path of the project, only when the text needs it (`NamesWithoutSchema`) | No |
| `RowColumns` | The columns of `NEW` and `OLD` in a body in `plpgsql`, with their place ([trigger.md](trigger.md)) | No |
| `BodyPosition` | Where the text starts, counted from the name of the function, so that a change above the function does not change the element | No |

`RoutineResolver.ResolveBody` does the same for a text in `sql` and for a `SqlBody`: `QueryAnalysis` for tables and columns, `ExpressionResolver` for the rest, `RoutineResult` for the last statement. The arguments are one more item that the statements see: `f.a`, `a` and `$1` ([view.md](view.md)). A column has priority over an argument with the same name, as in PostgreSQL.

**The search path decides what is certain** (`SearchPathOf`). It is the one of the function, or else the one of the project. With `"$user"` in it, nothing is certain and nothing is reported.

Statements that `QueryAnalysis` does not read, such as `CREATE TEMP TABLE`, make the rest uncertain. `DeclaredTypes` looks for the types of the variables in `plpgsql`, because PostgreSQL does it when it creates the function.

### PL/pgSQL

`PlpgsqlQueries` (`PGDT.Parsing`) gives the SQL inside a body, the variables, and what fills each `record`. `PlpgsqlBody` runs the same analysis on it, and turns each finding into a **warning**. `ProjectOptions.CheckPlpgsqlBodies` turns them off, but not the dependencies.

- **When in doubt, nothing.** The tree does not say in which block a variable is, so a variable counts in the whole body, and two variables with one name have no type. Tables that the body makes or changes, and those whose name is in a text with `TABLE`, are unknown.
- **The tree only has the line of a statement.** `PlpgsqlQueries.Locate` looks for the text from there. The place is good for a warning, and not to change the script: renames do not touch these bodies.
- **The columns of a `record`** are those of the queries that fill it, unless something else does (`EXECUTE`, `:=`, a cursor without a query).
- **A name that is a column and a variable** (PGDT2071) is only reported for arguments and variables of the first block, which every statement sees. `ORDER BY` and `DISTINCT ON` look at the names of the result first; the columns of `ON CONFLICT` count.
- A trigger function can read tables that `REFERENCING` names, so an unknown table without a schema is not reported there.

`tests/PGDT.Elements.Tests/Plpgsql` has the functions that measure this: `PlpgsqlOracleTests` runs each one in PostgreSQL. **Add one there for each change of the analysis.** Today: 43 functions that work, without any warning, and 37 that fail: 30 have a warning, and 7 are what the user documentation says that PGDT does not see.

## Calls

- `ProjectCatalog.FindRoutines` gives the functions of the project next to those of the packs. Everything that resolves a call sees them.
- **Which overload a call means is not always known**: `CallTypes.Choose` returns `null` when a type is missing or when several fit. All those that can be meant are then soft dependencies.
- **A rename of one overload only changes the calls that mean it** (`Overloads`): the types of each call decide, before and after. `RenameEngine` also compares which function each call means, and refuses a rename that would change one.
- `t.f` is a call of `f` for a row of `t`: `QueryAnalysis.Of` writes it as `f(t)`, because `t.f` has no place for a schema.
- `'f'::regproc` and `'f(integer)'::regprocedure` are dependencies too.
- A deployment creates what calls `f(1)` again after the drop of an overload that would take the call (`OperationOrdering.AddSourceRules`), and compares calls by the types of the parameters (`AddedCasts`).
- PostgreSQL replaces a function in `sql` by its body, so PGDT cannot tell that an index on a `STABLE` one is refused: `IsReplaced`.
- The columns of `SELECT * FROM f()` come from its `OUT` arguments, its `RETURNS TABLE`, or the columns of the table or composite type that it returns. `ViewKind.Expand` finds the function with `FindAll`.

## Changes

`RoutinePlan` chooses: `ALTER FUNCTION` when only attributes change, `CREATE OR REPLACE` when PostgreSQL accepts it, else a drop and a creation (`RoutineComparison.MustReplace`). PostgreSQL refuses `OR REPLACE` for another result, another name of an argument that had one, a default value that goes, and a function that becomes a procedure.

A column whose default value calls a function that is dropped keeps its place: `ColumnKind.GetReattached` gives the property, and `ColumnPlan` writes `DROP DEFAULT` with `Leaves`, then `SET DEFAULT`. A generated column is created again.

The function of `SUBTYPE_DIFF` cannot be dropped while the range that uses it holds data: the range is replaced next to the old one, which still needs the old function. The plan is then PGDT4004.

## Traps

- **The types after `DECLARE` are the only part of a body in PL/pgSQL that a rename changes.** `DeclaredTypes` has what they mean, and `ResolvedBody` the text without them: `ReadTexts` puts both in what the rename engine compares.
- The tree of PL/pgSQL leaves out a number that is 0: a missing `varno` is the first variable, often `new`. Use `DatumOf`.
- **A function can have the name of the table that it reads**: `t.x` is then a column of `t`, or else the argument `x`. PostgreSQL writes arguments like this in `pg_get_function_sqlbody`.
- `NamesWithoutSchema` also looks at the constants: `nextval('numbers')` needs the search path during the deployment.
- `IMessage.Walk()` leaves out some of the nodes that hold others. Use `RoutineQueries.NodesOf` to replace a node.
- **Npgsql cuts a command at each semicolon**, and does not know `BEGIN ATOMIC`. Use an `NpgsqlBatch`, as `DeploymentExecutor` and `PostgresServer.ExecuteAsync` do.
- `pg_get_function_sqlbody` writes names with the search path of the session, which the reader empties, and adds the name of the function to an argument when a column has the same name.
- `pg_get_expr` gives all the default values of the arguments in one text. The reader asks for them one by one.
- `RETURNS mood ... AS 'SELECT ''sad'''` is refused: the last statement gives a `text`. In an `INSERT`, the same text gets the type of the column (`QueryAnalysis.Assigned`).
- A `SET search_path` in a function also changes how `CREATE FUNCTION` reads its body.

## Tests

`RoutineOracleTests` has what PGDT and the servers accept. The cases and the mutations of the convergence harness start with `function-` and `procedure`. `RoutineTests` of the convergence tests has what a deployment keeps, and the one of `PGDT.Elements.Tests` the places of problems in bodies. `PlpgsqlTests` and `PlpgsqlOracleTests` are about PL/pgSQL.
