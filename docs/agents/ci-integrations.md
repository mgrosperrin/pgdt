# CI integrations

- They run `pgdt` and read its [contract](cli.md): the exit code first, then the JSON. They add no logic about databases.
- **Get `pgdt`**: the .NET tool `PGDT.Tool`, or an archive `pgdt-<runtime>.tar.gz` with `SHA256SUMS`, which `.github/workflows/dist.yml` makes.
- **Show the problems of a project**: `dotnet build` writes `obj/<configuration>/<project>.build.json`. `pgdt compile --manifest <that file> --output sarif` gives SARIF for code scanning, with paths from the current folder: run it from the root of the repository. Not tried yet: a real upload to code scanning. GitHub wants a place for each result, and those without one get the file of the command, or else the root folder.
- **Comment a pull request**: `pgdt report --output markdown --output-file report.md`.
- **Passwords**: in `PGPASSWORD`, never in an argument. With Azure, `--auth entra` uses the workload identity of the job.
- Their languages: they set none, and a user can set `PGDT_UI_LANGUAGE`.

## GitHub Actions

`actions/` has one folder per action, with an `action.yml` and a `main.js` of two lines that calls the bundle that they share. Users write `uses: mgrosperrin/pgdt/actions/<name>@v1`: GitHub runs what is in the repository, without a build. So **`actions/dist/` is committed**, and `npm run bundle` writes it again after each change. `.github/workflows/actions.yml` fails when it is old.

The work itself is in `integrations/shared/`, for Azure Pipelines too. It has no dependency, and calls a `Host` for what a CI system does in its own way.

| File | |
|---|---|
| `shared/tool.ts` | Finds `pgdt`, or installs it: release archive with its checksum, then .NET tool |
| `shared/connection.ts` | Takes the password out of the connection string |
| `shared/inputs.ts` | Reads inputs, and gives the options that three actions share |
| `shared/program.ts` | Runs a program with the few variables that it needs, and explains the exit code of `pgdt` |
| `shared/build.ts`, `shared/deploy.ts` | What the actions do |
| `actions/src/host.ts` | The `Host` of GitHub, with its identity for Microsoft Entra ID |
| `actions/src/comment.ts` | The comment of a pull request |
| `messages.json`, in both | All the words that are written |

**Test**: `cd actions && npm ci && npm test`, with Node 22 or later. The tests run the bundle as GitHub does, with variables for the inputs and small scripts in place of `pgdt` and `dotnet`. These scripts must answer as the real programs do: look at `docs/schemas/` first. The job `end-to-end` of the workflow uses the real ones and PostgreSQL, and is the only test of artifacts.

**Rules**

- A secret goes to `pgdt` in a variable, and `secret()` hides it in the log. GitHub hides nothing in a comment or in an artifact: remove `Connection.secrets` from what you write there.
- What `pgdt` says can come from a database that others change: `Host.open` shows it, so that a line cannot give orders to the agent.
- Never write the command that runs: its arguments have the values of variables.
- An input that changes a result has a test for a wrong value.
- `package.json` has the version of `Directory.Build.props`, because an action installs the `pgdt` of its own version.

**Release**: move the tag `v1` to each version 1.x. The Marketplace only lists a repository with one `action.yml` at its root. The owner decides whether there is one (section 10 of the [plan](../plan/00-overview.md)). `eng/mirror-actions.sh <checkout>` then copies the actions there, and publishes nothing.

## Azure Pipelines

`integrations/azure-pipelines/` is an extension for Azure DevOps. The agent downloads each task apart, so `npm run bundle` gives each one its own copy of the program, in `dist/`, which is not committed. `npm run package` makes the `.vsix`.

| File | |
|---|---|
| `tasks/<name>.json` | Inputs, outputs and labels of a task. The id never changes |
| `src/host.ts` | The `Host` of Azure: service connections, orders to the agent, identity for Microsoft Entra ID |
| `src/messages.json` | The words that only Azure needs |
| `vss-extension.json` | The extension and its service connection type. The publisher is a placeholder: the owner chooses it (section 10 of the [plan](../plan/00-overview.md)) |
| `bundle.mjs` | Writes `task.json` with its messages, the strings for translators, the program and the licenses |
| `samples/` | Pipelines that the guide shows |

The inputs have the names of the GitHub Actions in another form: `allow-data-loss` is `allowDataLoss`. The shared code uses the first form, and `Host.input` translates.

**Test**: `cd integrations/azure-pipelines && npm ci && npm test`. The tests run each task as the agent does, with small scripts in place of `pgdt` and `dotnet`. Nothing here runs in a real Azure DevOps: try the extension in a private organization before a release, with each kind of connection.

**Add a task**: write `tasks/<name>.json` with a new id, add it to `src/main.ts`, then to the guide. A test compares the inputs with what the shared code reads.

**Version**: `task.json` only has numbers, and an agent keeps a task until they change. They come from `package.json`: before version 1.0.0, a pipeline writes `PgdtPublish@0`. To try twice in a private organization, give another number each time: `PGDT_TRY=2 npm run package`.
