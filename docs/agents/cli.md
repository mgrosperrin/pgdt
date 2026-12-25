# The command line

`pgdt` is what the IDEs and the CI integrations run (decision P4). They never compare, plan or deploy by themselves: if something is missing, add it here.

## The contract

These stay the same in all versions 1.x: names of commands and options, exit codes, JSON fields and their meaning, enum values, and the ids of Diagnostics and Messages. Adding is allowed: a command, an option, a JSON field, an enum value of a field that the schema says can grow. Anything else needs `schemaVersion` 2 or a new major version.

- **Names**: `--source` and `--target` for the two sides, `--connection` for one database, `--output` for the format and `--output-file` for the file. A new command uses the same words.
- **Exit codes**: 0 to 4, in `ExitCode`. Wrong arguments are 4, and not 1 as step 21 of the plan says: 1 only means that the project has errors, so that a build can tell them apart.
- **Output**: one document for `json` and `sarif`, also after a failure. Diagnostics always go to stderr as text. What a command says while it works goes through `Say`, which chooses the writer and follows `--verbosity`: never write to `_output` yourself.
- **Secrets**: a connection string, a password, a token and the value of a variable never go in an output (rule C10). `--verbosity detailed` shows the SQL of operations, and not the one of the scripts of a project, where variables have their values.

## Add a command

1. Write a `CommandAction` in a file of the partial class `CommandLineTool`, and add the `Command` to the list in the constructor. Set `Text`, `Json` (without `schemaVersion` and `diagnostics`) and, with `HasMarkdown`, `Markdown` of `invocation.Result`.
2. Write `docs/schemas/<name>-result.schema.json`. Shared parts are in `result.schema.json`.
3. Add it to `ContractTests`, which checks its JSON and SARIF, and its exit codes.
4. Say in `HelpTests.Guides` what to read about it, then run `PGDT_ACCEPT_SNAPSHOTS=1 dotnet test tests/PGDT.Cli.Tests --filter FullyQualifiedName~HelpTests`: this writes `docs/user/reference/cli.md` and the snapshots of the help. Without it, the test fails when the page is old.

Static fields of the partial class that use one another must be in the same file: C# does not say in which order it initializes those of several files.

## Partial deployment

`DifferenceSelection` (`PGDT.Comparison`) takes ids of top-level Differences and gives a comparison whose Source is the Target with these Differences only. The planner does not know about it. It adds what is needed, and leaves out what needs something excluded; `SelectionTests` and the convergence test `A_change_can_be_published_one_difference_at_a_time` check that the result can always run. A new element kind needs nothing special, unless it is implied by another one or renamed with it.

## Reserved for step 19

| Command | Options | JSON, besides the common fields |
|---|---|---|
| `import` | `--connection`, `--auth`, `--password-stdin`, `--output-directory`, `--name`, `--layout by-schema-kind` | `project` (path), `files` (list of `path`), `unsupported` (list of `element` and a message) |
| `update-project` | `--project`, `--source`, `--include`, `--exclude`, `--selection-file`, `--auth`, `--password-stdin`, `--dry-run`, `--yes` | `files` (list of `path` and `change`: `create`, `alter`, `delete`), `selection`, `applied` (true or false) |

Step 19 wrote `--output <dir>` for `import` before `--output` meant the format: it is `--output-directory`. Schemas: `import-result.schema.json` and `update-project-result.schema.json`.
