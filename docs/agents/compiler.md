# Compiler

`src/PGDT.Compilation` turns definition scripts and project options into a Model and Diagnostics. It knows no element kind: those are in `src/PGDT.Elements`. `src/PGDT.Cli` runs it as `pgdt compile`.

```csharp
var compilation = ProjectCompilation.Create(ElementKinds.All, options, extensions).WithAddedFiles(files);
var result = compilation.GetResult(cancellationToken);          // Model, Diagnostics, CreationOrder, HasErrors
var next = compilation.WithChangedFile("app/customer.sql", text); // keeps everything that the change does not touch
```

A Model is always there, even with errors: it has what could be understood. Use it to help the user, never to deploy.

## Phases

| Phase | Where | Depends on |
|---|---|---|
| Load: read files, in UTF-8, and references | `SourceFile`, `BuildManifest`, `ReferenceLoader` | the disk |
| Parse, reject, bind | `BoundFile`, `StatementRules` | one file |
| Provide: the objects of PostgreSQL and of extensions | `ProvidedCatalogs` | the elements whose kind is an `ICatalogSource`, those of referenced Packages included |
| Assemble: signatures, children defined elsewhere, generated names, copies of templates, implicit elements, supplements | `Assembler` | all files |
| Resolve names, collect dependencies | `ResolvedElements` | one element, and the names that it looks for |
| Validate | `ProjectCompilation` | the Model |
| Order | `DependencyGraph.Order` | the Model |

**The order of files and statements never changes the Model.** Bound elements are sorted by path, then by position. That order only decides which of two definitions is reported as the second one.

## What makes it incremental

- **A file** is parsed and bound once, as long as its text does not change. So a binder must not know anything about other files.
- **An element** is resolved again only if it changed, if it moved (its Diagnostics have places), or if a name that it looks for now means something else. `SymbolTrace` records each question that a resolver asks to the `SymbolTable`, and its answer. So a resolver must ask through its `ResolutionContext`, and **must not use the `Origin` of another element**: a move is not in the trace.
- **A copy** (a view that takes columns, a table made with `LIKE` or `INHERITS`) is made again only if the element changed, or if what it asked to its `ExpansionContext` now has another answer. `ExpansionMemo` records the questions, as `SymbolTrace` does. So an `ITemplateExpander` must ask through its context.
- **The catalogs** change only with the elements that provide them. Then everything is resolved again.
- Assembly, validation and ordering run each time, on all elements. Their cost grows with the number of elements only. With 10,000 tables of four columns, one changed file takes about a second on a small machine; with 10,000 elements in total, about a fifth of that.

`IncrementalTests` compares the result of random edits with the one of a new compilation. If it fails after you add a resolver, the resolver reads something outside its context.

A `ProjectCompilation` is immutable. Several threads can use it, and a cancelled `GetResult` can be called again.

## Rules for statements

`StatementRules` rejects what no kind may ever read (ADR 0009): `DROP`, renames, data, `DO`, temporary objects... each with its code and its advice. Everything else is offered to the binders.

A statement or an `ALTER TABLE` command that no `StatementShape` accepts is an error, never ignored:

- PGDT1015 when `CREATE` can say it, from the list in `StatementRules.CreateCanSay`;
- PGDT1016 otherwise: "not supported yet".

So a kind that wants to read an `ALTER` form only declares its shape. If its `CREATE` can say the same thing, do not declare it. `StatementName.Of` gives the words of a statement for a message, such as `ALTER TABLE ... ROW LEVEL SECURITY`; it takes them from the script.

A Diagnostic is on the name that it is about, or on the first word of the statement, never on the whole statement.

## Catalogs from elements

A kind that brings objects which no script describes implements `ICatalogSource` (in `PGDT.Catalogs`), as `ExtensionKind` does. It gets its elements before they are resolved, so without implicit ones, and returns catalogs. When it does not know its objects, it returns `UnknownCatalog.Instance`, so that no name is reported wrongly.

The references of the project are in the service `ReferencedExtensions`.

## The build manifest

`pgdt compile --manifest <path>` reads a JSON file, and MSBuild writes it (step 06). `BuildManifest` is the reader.

```json
{
  "schemaVersion": 1,
  "projectDirectory": "..",
  "output": "bin/Debug/Shop.pgpac",
  "name": "Shop",
  "version": "1.2.0",
  "properties": {
    "postgresVersion": 18,
    "searchPath": ["public"],
    "checkPlpgsqlBodies": true,
    "treatWarningsAsErrors": false,
    "warningsAsErrors": [],
    "noWarn": ["PGDT1012"]
  },
  "items": [
    { "kind": "build", "path": "app/customer.sql" },
    { "kind": "postDeploy", "path": "after/seed.sql" }
  ],
  "references": [
    { "kind": "extension", "name": "pg_trgm", "version": "1.6" },
    { "kind": "extension", "path": "packs/postgis.json" },
    { "kind": "role", "name": "app_owner" },
    { "kind": "package", "path": "../Shell/bin/Debug/Shell.pgpac", "mode": "merge" }
  ]
}
```

- `schemaVersion`, `output`, and the `kind` and `path` of an item are required. A member that PGDT does not know is an error: it would be a setting without effect.
- `projectDirectory` is relative to the manifest, and is its folder by default. All other paths are relative to `projectDirectory`, and Diagnostics show them as written, with `/`.
- A file listed twice is compiled once, even when its path is written in two ways: MSBuild patterns often overlap. Every path of the manifest can have the separator of Windows.
- The output is a Package. `name` is by default the name of the output file, and `version` is `1.0.0`.
- An extension has a `name` for a built-in pack, or a `path` for another one. Its `version` is optional: PGDT3016 warns when the pack describes another one.
- A role only has a `name`: it is a role that the scripts can name (`ProjectOptions.Roles`).
- A package has a `path`, and a `mode`: `external` (by default) or `merge`. `nuGetId` is the NuGet package that contained it, for messages. See [sdk-and-package.md](sdk-and-package.md).
- Kinds of items: `build`, `preDeploy` and `postDeploy`, in the order in which they run; `refactorlog`, whose files are put together ([refactorlog.md](../user/reference/refactorlog.md)).

Change `BuildManifest.SchemaVersion` when an older reader would be wrong.

## The command line

`CommandLineTool` is the whole command, without the process around it, so tests call it directly.

| Exit code | Means |
|---|---|
| 0 | Success |
| 1 | The project has errors; no output is written |
| 4 | The command could not work: arguments, manifest, disk, bug |

2 and 3 are for differences and data loss. The numbers never change.

- Diagnostics always go to stderr, as MSBuild reads them. stdout is for results, and `--output json` puts the Diagnostics there too: see [cli.md](cli.md).
- Messages become text here and nowhere below, in the language of `--locale`, then of `PGDT_UI_LANGUAGE`, then in English (decision P11). The language of the machine is never used. This is why arguments are read by `CommandArguments` and not by a library, and why the text of a .NET exception is not shown, except for a bug (PGDT0005).

## The edit engine

`PGDT.Refactoring` changes a name in the scripts of a `ProjectCompilation`. `RenameEngine.Rename` returns a `RenameResult`: the text edits, the operations to record, and Diagnostics. It writes nothing: `pgdt refactor rename` and the language server do.

- The Model that the scripts must give is known first: `ModelRenamer` makes it. The engine looks for edits that lead to it, and proves the result by compiling. It returns an error rather than something close.
- `NameChange.Find` gives the places where a token can be the name, and whether this is likely. It knows SQL tokens and nothing about kinds.
- `Relevant` limits the places to the statements of the elements that change. Statements that define nothing, such as `COMMENT ON`, always count.
- `Score` says how far each statement is from what is expected. `TryAll` changes one place in every wrong statement at once, and keeps what helps, so the number of compilations depends on the largest statement and not on the project. `TryEach` is for a statement that is wrong because of another. `Simplify` takes back what was not needed.
- Names that PostgreSQL generates change with the scripts, and not in a database. `FollowGeneratedNames` pairs the old and the new ones by statement, and adds a rename for each.
- What it cannot check goes to the user as PGDT3018.

When the engine finds no edit for something that should work, print the score of each try before you add a rule: most often a place was not a candidate.
