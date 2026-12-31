# The language server

`src/PGDT.LanguageServer` keeps a live Model of each project of a workspace, and answers Visual Studio and VS Code over the standard input and output. Why it is made this way: [ADR 0021](../adr/0021-language-server-on-streamjsonrpc.md).

## Parts

| File | Role |
|---|---|
| `Session` | One client, in its language: the methods of the protocol, and Messages turned into text |
| `Workspace` | Projects and open documents. It has no language and knows no client, so several sessions can share one |
| `ProjectEvaluator` | Asks MSBuild what a project has |
| `ProjectSnapshot` | A project at one moment, immutable. A request uses one from start to end |
| `FileSymbols` | What the names of a file mean |
| `ElementText` | Elements written for people: descriptions and scripts |
| `Protocol/` | The records of LSP (`Lsp.cs`) and of the methods of PGDT (`PgdtProtocol.cs`) |

A client says the language and the folders when it connects: `locale` and `workspaceFolders`, as in the protocol. One that cannot, as Visual Studio, writes them in `initializationOptions` (`locale` and `folders`), which count first. A folder can be a `.pgproj` file: then it is this project only.

## From a change to the Diagnostics

1. **Evaluate.** `dotnet msbuild -t:PgdtWriteBuildManifest` writes the [build manifest](compiler.md#the-build-manifest), and builds nothing. This happens when the project opens, when a `.pgproj`, `.props`, `.targets` or `global.json` changes, and when a script appears or disappears. NuGet restores first when one of these files is newer than its last restore. A restore runs alone: it also writes in the folders of the projects that this one references, and two at the same time fail about 1 time in 60 on a busy Windows machine.
2. **Load.** `BuildManifest.Load` reads the scripts and the Packages. Another project of the workspace gives its Package from its live Model, so nothing has to be built or saved. Projects that use each other in a cycle fall back to the Packages of the disk.
3. **Compile.** A change of text calls `ProjectCompilation.WithChangedFile` at once, and the result is computed 50 ms later, unless another change comes: then the work is cancelled.
4. **Publish.** `Workspace.Compiled` tells the sessions, which send the files whose Diagnostics changed. When the Model changed, the projects that use this one load again.

A question (`FindAsync`, `AllAsync`) always sees the changes of documents that came before it: the methods of a session start one after the other, and state changes happen before the first `await`. It waits for the first load of a project. Later, while MSBuild reads the project again, or when it cannot, the answers come from the project as it was, with the new text of its documents.

Many things happen at once, so remember, when you change `Workspace`:

- What changes during a load can be older or newer than what the load read. `CatchUp` looks at the end: it reads the touched files again, and loads again when another project gives something else than what was taken.
- An evaluation has its own cancellation, because a new load without an evaluation waits for the one that goes on.
- Compilations can end in another order than they started. Each snapshot has a version, and a session never publishes an older one after a newer one.
- A document has one text for each session that shows it. The last one that changed is what counts.

## What a name means

The compiler gives the place of each definition, and one place for each dependency. `FileSymbols` completes it: a token with the name of an element that its statement defines or uses is that element. Aliases, parentheses (`users (id)`) and the word before a dot choose between columns of the same name. For `COMMENT`, `ALTER`, `GRANT` and `REVOKE`, which make no dependency, the complete name is looked up in the Model. An alias counts for the parentheses where it is. The arguments of a routine, and the variables of a PL/pgSQL body, hide columns of the same name (`RoutineNames`). A word that stays ambiguous has no meaning: it is better to say nothing.

## Add a feature

1. Add the records to `Protocol/Lsp.cs`, and the capability to `ServerCapabilities`.
2. Add a method to `Session`, with `UseSingleObjectParameterDeserialization`. `AnswerAsync` finds the project and the file, and answers with nothing for a file of no project.
3. Work on the `ProjectSnapshot` only. Never read the disk or the open documents in a request.
4. Text is a Message, rendered with `_text`. Ids, such as kinds and states, are never translated.
5. Test it with `TestWorkspace` and `TestClient`.

## Help while the user writes

The text of someone who writes is most often wrong, so the compiler has nothing to say about its statement. `Editing/` works on tokens instead, with the last `ProjectSnapshot` that is ready: `Workspace.LatestAsync` never waits for a compilation.

- `Cursor` finds the statement around the place, also inside a body or after a quote that is not closed.
- `QueryScope` finds the tables that the place can use: `FROM`, `WITH`, subqueries, and aliases by level of parentheses.
- `Completer` turns the words before the place into flags of `Expected` (relation, column, type, role…), then flags into proposals. To support a new place, add its words to `Completer`, and a line to `CompletionTests`.
- `SignatureFinder` finds the call around the place.

A proposal replaces the word at the place and nothing else; `RandomTests` checks it with random texts.

## Changes of files

The server never writes a file. Rename and code actions give a `WorkspaceEdit` with `documentChanges`, and the version of each open document, so that an editor refuses a change that comes too late.

- **Rename** is `RenameEngine`, as in the command line, with the refactorlog in the same edit. The new name is read as SQL. What only a person can decide goes to `window/showMessage` and `pgdt/renamePlaces`, never to the edit.
- **Code actions** are in `ActionFinder`. A Diagnostic is about the element that a statement defines, not about the exact word, so `PlacesOf` looks for the name of its first argument in the statement. To add an action: a case in `Repair`, a Message, a line in `ActionTests` and in the table of `docs/user/ide/editor.md`.
- `ProjectFile` adds an item to the text of a project file, and keeps all the rest.
- The client sends the open project files and refactorlogs too (`didOpen`, `didChange`), not only the scripts: the server computes an edit from what it knows, and a file with changes that nobody saved would be spoiled.
- An editor that does not announce `resourceOperations: create` gets no action that needs a new file.

## The protocol of PGDT

These methods are for the project explorers of the two extensions. `experimental.pgdtProtocolVersion` in the capabilities, and `protocolVersion` in `pgdt/projects`, say the version: **1**. It changes when an existing client would break. New fields can come without that, so a client ignores those that it does not know.

A value that people read comes as `{ "id": "table", "label": "table" }`: the id never changes, the label is in the language of the session. A project is known by the URI of its file.

| Method | Parameters | Result |
|---|---|---|
| `pgdt/projects` | | `protocolVersion`, `projects`: each with `uri`, `name` and `state` (`loading`, `ready`, `failed`) |
| `pgdt/projectModel` | `project` | `project`, `schemas` (each with `name`, `label` and `kinds`; the group of what is in no schema has no `name`), `references` |
| `pgdt/buildStatus` | `project` | `errors`, `warnings`, `output` (the Package, when it exists), `isOutputCurrent` and `postgresVersion` |
| `pgdt/elementScript` | `project`, `element` (an id of `projectModel`) | `script`, or `null` for something that is not a top-level element |
| `pgdt/document` | `uri` with the scheme `pgdt-package` | `text`: a script of a referenced Package, to show read-only |

| Notification of the server | Parameters |
|---|---|
| `pgdt/projectChanged` | A project, as in `pgdt/projects`: it is new, or its state changed |
| `pgdt/projectRemoved` | `project` |
| `pgdt/renamePlaces` | `element` (its old id) and `places` (locations): where the old name still is after a rename |

An element has `id`, `name`, `kind`, `location` and `children`. A reference has `kind` (`extension`, `package`), `name`, `version`, and for a package `mode` (`external`, `merge`), `source` (`project`, `nuget`, `file`), `nuGetId` and `projectUri`.

A request about a project that is not there, or that cannot be read, fails with the code `-32803` (`RequestFailed`).

## Robustness

- A request that throws gets an error with the type of the exception only, and the server goes on. The log has the stack. The text of an exception can quote a script, so it is never written (rule C10).
- The log is `pgdt-<user>/language-server-<time>-<process>.log` in the temporary folder, or the file of `--log-file`. Each line is also sent as `window/logMessage`.
- The standard output belongs to the protocol. `Program.cs` takes it first, and sends `Console.Out` to the standard error.

## Speed

Targets: an empty workspace starts in less than 1 s; a project of 2,000 files and more than 10,000 elements loads in less than 10 s; Diagnostics come less than 300 ms after a key. Measured on 4 virtual processors at 2.1 GHz: **0.25 s, 4.3 s and about 250 ms**, 50 of which are the wait for another key. The first changes after the start take up to 450 ms, until the runtime has optimised the code. Proposals come in less than 150 ms in the same project. `SpeedTests` prints the numbers, with higher limits because tests share the machine. The time is mostly that of the compiler: see [what makes it incremental](compiler.md#what-makes-it-incremental).

## Tests

- `tests/PGDT.LanguageServer.Tests` drives the server through JSON, in memory. `TestWorkspace` plays the role of MSBuild. `client.SettleAsync()` waits until nothing is left to do, and until the client has read the notifications: never use a delay.
- `LanguageServerTests` in `tests/PGDT.Sdk.Tests` uses the real MSBuild.
- After a change of the protocol, also run a session with `vscode-languageserver-protocol` from npm, the library of VS Code: open, change, ask each feature, close, `shutdown`, `exit`. Its `is` functions check the results. This was done by hand for version 1.
