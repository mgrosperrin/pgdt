# Parsing

Two projects: `PGDT.Text` (source text, spans, lines) and `PGDT.Parsing` (`ISqlParser` over libpg_query). The choice and its evidence are in [ADR 0008](../adr/0008-libpg-query-parser.md).

```csharp
var script = PostgresSqlParser.Instance.ParseScript(SourceText.FromBytes(bytes));
foreach (var statement in script.Statements)
{
    if (statement.Statement is CreateStmt table)
    {
        TextSpan? name = statement.GetNameSpan(table.Relation.Location);
    }
}
```

- `PostgresSqlParser.Instance` has no state and is safe to call from several threads.
- `script.Errors` has at most one error per statement, and `script.Statements` still has all the valid ones. Only an unclosed quote or comment hides what follows it.
- An error's `Detail` comes from PostgreSQL, in English. It is an argument of a Message, not a text to show alone (rule C13).

## The parser stays replaceable

Use the node types of `PgSqlParser` anywhere, with their tree helpers (`Walk`, `Descendants`, `EqualsIgnoringLocations`). Never call its functions outside `PGDT.Parsing`: `eng/BannedSymbols.Parser.txt` bans `Parser` and `Deparse`. They have defects that `ISqlParser` corrects.

## Offsets

- Everything in PGDT counts UTF-16 characters from the start of the text, without the byte order mark. A line ends with LF, CRLF or CR.
- A node's `Location` is in UTF-8 bytes, gives only a start, and is negative when unknown. Convert it with the `GetTokenSpan` or `GetNameSpan` of the **statement it comes from**: after a syntax error, statements are parsed one by one and their locations no longer count from the start of the script.
- Many statements have no location for the name of their object. `GetNameSpanAfter("SCHEMA")` finds it after a key word.
- The text of an expression or of a query in the Model is written again, so its locations are not those of the script. A binder records the places with `ScriptPlaces.Record`, and the resolver takes them with `ScriptPlaces.Take` to say where a problem is. A new property with an expression needs both, and a case in `PlaceTests`.

## What to know

- **Splitting.** `Split` works on text that does not parse. A semicolon in the parentheses of `CREATE RULE` or in a `BEGIN ATOMIC` body does not end a statement. Unlike psql, a missing parenthesis elsewhere does not swallow the statements that follow.
- **psql commands** such as `\connect` are syntax errors. They end with their line, so the SQL of the next line is read.
- **`Walk` and `Descendants`** leave out the node they start from.
- **Too deep.** Several thousand nested expressions, or `a || b || ...` terms, give an error of kind `TooComplex`, not a crash. The parser accepts about 2,000 levels on Linux, fewer on Windows, and a thread of .NET has a stack of 1.5 MB, which the code of protobuf fills with 200 levels on Windows. Code that calls itself for each level must therefore check `DeepRecursion.HasRoom`, and continue with `DeepRecursion.Run` when there is none. A stack that overflows ends the process: the CI log then only says that the test process did not respond.
- **Native threads.** libpg_query takes a key of the system for each thread that runs it, and never gives it back. After about a thousand threads, other libraries of the process fail, with errors that do not name the cause. All its calls therefore go through `NativeThreads`, which has a few threads with a large stack.
- **Deparse** gives SQL with the same meaning, not the same layout, and loses comments. A tree that was read can be too deep to be written, above all on Windows: this is a `TooComplexStatementException`, which the compiler turns into PGDT1003. The library writes some names without quotes; `Deparser` corrects those in the corpus file `names-that-need-quotes.sql`. When you deparse a new kind of statement, add it there with names that need quotes. The library also wrote another meaning for `bpchar` without a length, `xmlparse(... PRESERVE WHITESPACE)` and `xmlroot`, which `Deparser` writes itself: when you add a construct, check in a corpus file that the tree of the text is the same. `GRANT ... ON PARAMETER` and a routine body that ends with `$` are refused with an `ArgumentException`.

## PL/pgSQL

`ParsePlpgsql(statement)` reads the body of a `LANGUAGE plpgsql` routine and gives exactly one of:

- `Function`: the tree. It is JSON (`PlpgsqlFunction.Datums`, `Queries()`), not typed nodes.
- `Error`: PostgreSQL would refuse the routine. The span is the token to blame, or the line of the statement.
- `UnsupportedReason`: the parser cannot tell. **Never report it as a mistake in the user's code.**

The parser has no catalog, and takes a type it does not know for a composite one. PGDT gives it temporary type names, so read the types of variables in `Variables`, and those of parameters in the statement. An enum and a composite type look the same: PGDT tries both, and answers `UnsupportedReason` when the error depends on the guess. Bodies with about 20 nested blocks or more are unsupported too: the library cannot read its own result. The text of dynamic SQL (`EXECUTE`) is not parsed.

`DO` blocks are not supported: definition scripts refuse them.

`PlpgsqlQueries.Read(result)` gives the SQL of the body as parsed statements, with their place, the variables, and what fills each record. Prefer it to the tree.

`RoutineText.Find(statement)` says where the body is in the script, and `ToScript` turns a place in the body into one of the file. When `IsExact` is false (`E''` strings with backslashes, strings in several parts), only a line, or the whole body, has a place.

## Native library

`pgsqlparser` contains `libpg_query` for win, linux, linux-musl and osx, each on x64 and arm64.

| Deliverable | Needs |
|---|---|
| `PGDT.Tool` (CLI) and `PGDT.Sdk` (compiler process, ADR 0007) | All eight: one package runs everywhere |
| Language server in the VS Code extension | The one of its platform: one extension package per platform |
| Language server in the Visual Studio extension | win-x64 and win-arm64 |

`PGDT.Build` runs inside MSBuild and must not load it.

## Updating the parser

1. Change the version in `Directory.Packages.props`, `PostgresSqlParser.GrammarVersion` if the grammar changed, and `THIRD-PARTY-NOTICES.md`.
2. Run the unit and integration tests of `PGDT.Parsing.Tests`. The versions after libpg_query 18.1.0 quote names in deparsed SQL (remove `Deparser`) and change the JSON of PL/pgSQL trees.
3. Compare `dotnet run -c Release --project tests/PGDT.Benchmarks -- --filter '*'` before and after.

## Corpus

`tests/PGDT.Parsing.Tests/Corpus/<version>/<family>.sql`: statements by the first PostgreSQL version that accepts them (15 means 15 or older). Unit tests parse and deparse them all. An integration test asks each server to parse them without running them, so a statement in the wrong folder fails.
