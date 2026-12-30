# The VS Code extension

`extensions/vscode/`: TypeScript, bundled with esbuild. It shows what the [language server](language-server.md) knows, and starts `dotnet` for the rest. The logic belongs to the server, so that Visual Studio has it too.

| File | |
|---|---|
| `src/server.ts` | Starts and stops the server, and asks the methods of `protocol.ts` |
| `src/documents.ts` | Finds the projects, and gives the language `pgdt-sql` to their scripts |
| `src/explorer.ts` | The two trees |
| `src/commands.ts`, `src/tasks.ts`, `src/statusBar.ts` | What their names say |
| `src/catalog.ts`, `src/projects.ts`, `src/package.ts` | Logic without VS Code, for the unit tests |
| `src/cli.ts`, `src/pgdt.ts` | Run `pgdt`: without VS Code, then with its texts, its passwords and its progress |
| `src/connections.ts` | The saved connections, without VS Code |
| `src/databases.ts`, `src/deployment.ts` | The commands about databases, and the reports, scripts and deployments |
| `src/compare/`, `webview/`, `resources/compare.css` | The page of a comparison |
| `syntaxes/` | The grammar. A word that people use as a column name is not a keyword there |
| `eng/` | Bundle, check of the texts, packaging |

## Decisions

- **The language is `pgdt-sql`**, not `sql` nor `pgsql`, which other extensions use: they would receive our scripts, and our grammar would color theirs. A script gets it when it is under the folder of a `.pgproj` file, the nearest one. The server decides what the project really has.
- **Templates come from the catalog of `src/PGDT.Templates`**, which the bundle copies in `dist/templates.json`, and not from `dotnet new`: there is nothing to install, and it works offline. There are no snippets, because the completion of the server has them.
- **A build shows only what the server does not know** (`$pgdt-project`), so a problem is not there twice. `$pgdt` is for tasks that people write.
- **`GenerateFullPaths`** is a property that PGDT.Sdk understands: a problem matcher does not know the folder of a project. MSBuild says `true` when nobody does.
- **A folder must be trusted**, because MSBuild runs what a project says. `pgdt.server.path` has the scope `machine`: a repository cannot choose a program.
- **`pgdt` compares and deploys**, with its [contract](../user/reference/output-formats.md). The extension never decides what a change does. The `.vsix` has the `pgdt` of the same version, so both agree.
- **A password has one way out**: `--password-stdin`. The other parts of a connection are quoted in the connection string. A saved password is forgotten when the server or the user changes.

## The page of a comparison

`ComparePanel` has the state, runs `pgdt` and answers the page. The page (`webview/compare.ts`) only draws and tells what the user did, with the messages of `src/compare/protocol.ts`:

| To the page | |
|---|---|
| `start` | The texts, the kinds and the options: the page has no text of its own |
| `state` | The sides, the options, what is going on, the error, the notes |
| `items` | The Differences and those selected. Twice: once after `compare`, once with the risks of `report` |

| From the page | |
|---|---|
| `ready` | It can draw: the answer is `start`, `state` and `items` |
| `pick`, `swap`, `option`, `select` | What the user chooses |
| `compare`, `cancel`, `open`, `script`, `publish`, `updateProject`, `save` | What the user asks |

- `src/compare/view.ts` makes groups, filters and rows, without VS Code nor a page. Only the rows that can be seen are drawn: a test has ten thousand Differences.
- The page writes what it receives with `textContent`, never as HTML: names come from a database. Its CSP accepts one script.
- `src/compare/session.ts` reads a `.pgcompare.json` that anyone could have written: it keeps the options and ids that it knows.
- One thing runs at a time (`ComparePanel.work`), and nothing that it uses can change meanwhile. A connection that changes empties the result.
- A confirmation is about a report. `Deployment.publish` makes it again after the answer, and asks again when it is different.
- The page sends ids, and `ComparePanel` ignores those that it does not have.
- Colors are variables of the theme only.

## Test

```
cd extensions/vscode && npm ci && npm test
```

It checks types and texts, then runs the unit tests. The integration tests use a real VS Code, the real server and the real SDK:

```
eng/build.sh local-feed && eng/build.sh dist linux-x64
mkdir -p extensions/vscode/server
cp -r artifacts/dist/pgdt-language-server-linux-x64/. artifacts/dist/pgdt-linux-x64/. extensions/vscode/server
docker run -d --rm -e POSTGRES_PASSWORD=secret -e POSTGRES_DB=store -p 127.0.0.1:55433:5432 postgres:17-alpine
cd extensions/vscode && PGDT_POSTGRES=secret xvfb-run -a npm run test:integration
```

- `PGDT_VSCODE` names a VS Code that is there, when the download is blocked. The `.deb` of packages.microsoft.com can be extracted without an installation.
- `PGDT_POSTGRES` is the password of this server. Without it, `databases.test.ts` does not run and the output says so.
- `PGDT_EXTENSIONS` names a folder of installed extensions, to run `smoke.test.ts` on an installed `.vsix`.
- `commands.test.ts` and `databases.test.ts` replace the questions of `vscode.window`. This only works because the tests are in the extension.
- What no test covers is in [the manual list](vscode-manual-test.md).

## Package

`npm run package -- linux-x64` makes `pgdt-linux-x64.vsix`, with the server and the `pgdt` of `artifacts/dist`. Without a target, it makes the seven. The publisher is a placeholder: the owner chooses it (section 10 of the [plan](../plan/00-overview.md)).

## Add a command

1. A line in `commands` of `package.json`, with a `%key%` and its text in `package.nls.json`.
2. A method in `Commands`, with texts in `vscode.l10n.t`, then `npm run l10n`.
3. `menus` when it is about something of a tree. Hide it from the palette when it needs this thing.
