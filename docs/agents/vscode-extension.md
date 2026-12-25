# The VS Code extension

`extensions/vscode/`: TypeScript, bundled with esbuild. It shows what the [language server](language-server.md) knows, and starts `dotnet` for the rest. The logic belongs to the server, so that Visual Studio has it too.

| File | |
|---|---|
| `src/server.ts` | Starts and stops the server, and asks the methods of `protocol.ts` |
| `src/documents.ts` | Finds the projects, and gives the language `pgdt-sql` to their scripts |
| `src/explorer.ts` | The two trees |
| `src/commands.ts`, `src/tasks.ts`, `src/statusBar.ts` | What their names say |
| `src/catalog.ts`, `src/projects.ts`, `src/package.ts` | Logic without VS Code, for the unit tests |
| `syntaxes/` | The grammar. A word that people use as a column name is not a keyword there |
| `eng/` | Bundle, check of the texts, packaging |

## Decisions

- **The language is `pgdt-sql`**, not `sql` nor `pgsql`, which other extensions use: they would receive our scripts, and our grammar would color theirs. A script gets it when it is under the folder of a `.pgproj` file, the nearest one. The server decides what the project really has.
- **Templates come from the catalog of `src/PGDT.Templates`**, which the bundle copies in `dist/templates.json`, and not from `dotnet new`: there is nothing to install, and it works offline. There are no snippets, because the completion of the server has them.
- **A build shows only what the server does not know** (`$pgdt-project`), so a problem is not there twice. `$pgdt` is for tasks that people write.
- **`GenerateFullPaths`** is a property that PGDT.Sdk understands: a problem matcher does not know the folder of a project. MSBuild says `true` when nobody does.
- **A folder must be trusted**, because MSBuild runs what a project says. `pgdt.server.path` has the scope `machine`: a repository cannot choose a program.

## Test

```
cd extensions/vscode && npm ci && npm test
```

It checks types and texts, then runs the unit tests. The integration tests use a real VS Code, the real server and the real SDK:

```
eng/build.sh local-feed && eng/build.sh dist linux-x64
cp -r artifacts/dist/pgdt-language-server-linux-x64 extensions/vscode/server
cd extensions/vscode && xvfb-run -a npm run test:integration
```

- `PGDT_VSCODE` names a VS Code that is there, when the download is blocked. The `.deb` of packages.microsoft.com can be extracted without an installation.
- `PGDT_EXTENSIONS` names a folder of installed extensions, to run `smoke.test.ts` on an installed `.vsix`.
- `commands.test.ts` replaces the questions of `vscode.window`. This only works because the tests are in the extension.
- What no test covers is in [the manual list](vscode-manual-test.md).

## Package

`npm run package -- linux-x64` makes `pgdt-linux-x64.vsix`, with the server of `artifacts/dist`. Without a target, it makes the seven. The publisher is a placeholder: the owner chooses it (section 10 of the [plan](../plan/00-overview.md)).

## Add a command

1. A line in `commands` of `package.json`, with a `%key%` and its text in `package.nls.json`.
2. A method in `Commands`, with texts in `vscode.l10n.t`, then `npm run l10n`.
3. `menus` when it is about something of a tree. Hide it from the palette when it needs this thing.
