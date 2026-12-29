# Command line

```
pgdt <command> [options]
```

`pgdt --help` lists the commands, and `pgdt <command> --help` the options of a command. An option is written `--name value` or `--name=value`.

## Options of all commands

| Option | Meaning |
|---|---|
| `--diagnostics-format text\|json` | How errors and warnings are written, on the standard error: as MSBuild does, or in JSON |
| `--locale <tag>` | The language of the messages. The environment variable `PGDT_UI_LANGUAGE` does the same. Without them: English |
| `--help` | Shows the help |

## Exit codes

| Code | Meaning |
|---|---|
| 0 | The command did its work. There can be warnings |
| 1 | The project has errors |
| 2 | `compare --fail-on-diff` found differences |
| 3 | `publish` would destroy data, and changed nothing |
| 4 | The command could not work: wrong arguments, no connection, a file that cannot be written |

## compile

```
pgdt compile --manifest <path>
```

Checks a project and writes its [package](package-format.md). The [SDK](project-file.md) runs it when you build: you do not need it yourself.

## extract

```
pgdt extract --output <path> [--connection <string>] [--password-stdin] [--include-schemas <a,b>] [--exclude-schemas <a,b>]
```

Reads the structure of a database and writes it as a [package](package-format.md), without scripts. The package has the version of the server. The same structure on the same server gives the same bytes.

| Option | Meaning |
|---|---|
| `--output <path>` | The package to write. Its name without the extension is the name of the package |
| `--connection <string>` | The database. What it does not say comes from the environment: see [connecting to a database](../guides/connecting.md) |
| `--password-stdin` | Reads the password from the first line of the standard input |
| `--include-schemas <a,b>` | Only reads the objects of these schemas |
| `--exclude-schemas <a,b>` | Leaves out the objects of these schemas |

The package does not have:

- The schemas of PostgreSQL itself, and temporary objects.
- What belongs to an extension: only the extension is there, with its version and its schema. Extensions are always read, whatever the schemas that you choose.
- The objects that PGDT does not support yet. A warning says how many there are ([PGDT0014](../diagnostics/PGDT0014.md)), except for [a few things](../limitations.md#reading-a-database).

A schema whose name has a comma cannot be chosen with `--include-schemas` or `--exclude-schemas`.

## compare

```
pgdt compare --source <side> --target <side> [--format text|json|markdown] [--output <path>] [--fail-on-diff] [--password-stdin] [options]
```

Says what is different between two structures. A side is a package, a project or a connection string: see [Compare two structures](../guides/comparing.md).

| Option | Meaning |
|---|---|
| `--source <side>` | The wanted structure |
| `--target <side>` | The current structure |
| `--format` | The format of the report: see [output formats](output-formats.md). Without it: `text` |
| `--output <path>` | Writes the report to this file and not to the screen |
| `--fail-on-diff` | The exit code is 2 when there are differences |
| `--password-stdin` | Reads the password of each database from the standard input, one line for each, the source first |
| `--include-schemas <a,b>` | Only compares the objects of these schemas |
| `--exclude-schemas <a,b>` | Does not compare the objects of these schemas |
| `--exclude-object-types <a,b>` | Does not compare these types of objects, such as `extension` |
| `--exclude-objects <a,b>` | Does not compare these objects. `*` replaces any text, as in `app.tmp_*` |
| `--ignore-comments` | Does not compare comments |
| `--drop-privileges-not-in-source` | Also compares the [privileges](../objects/security.md#what-a-project-does-not-say-stays) that the source does not say |
| `--ignore-owner` | Does not compare owners |
| `--ignore-privileges` | Does not compare privileges |

## script, report and publish

```
pgdt script  --source <side> [--target <side>] [--profile <path>] [--output <path>] [options]
pgdt report  --source <side> [--target <side>] [--profile <path>] [--format text|json|markdown] [--output <path>] [options]
pgdt publish --source <side> [--target <side>] [--profile <path>] [--dry-run] [options]
```

`script` writes the SQL that gives the target the structure of the source, `report` says what it does, and `publish` runs it: see [Deploy to a database](../guides/deploying.md).

| Option | Commands | Meaning |
|---|---|---|
| `--source <side>` | all | The wanted structure: a package, a project or a connection string |
| `--target <side>` | all | The current structure. For `publish`, a connection string. Without it: the `connection` of the profile |
| `--profile <path>` | all | A [publish profile](publish-profile.md) |
| `--var <name>=<value>` | all | The value of a [variable](../guides/deploying.md#variables). Repeat it for several |
| `--password-stdin` | all | As for `compare` |
| `--output <path>` | `script`, `report` | Writes to this file and not to the screen |
| `--format` | `report` | See [output formats](output-formats.md#pgdt-report). Without it: `text` |
| `--dry-run` | `publish` | Runs everything in a transaction, then cancels it |

Every option of the [publish profile](publish-profile.md) is also an option of the three commands: `lockTimeout` is `--lock-timeout`.

## refactor

```
pgdt refactor rename --project <path> --element <name> --to <name> [--no-propagate] [--log <path>]
pgdt refactor list   --project <path>
pgdt refactor prune  --project <path> (--before <yyyy-MM-dd> | --all) [--yes]
```

`rename` changes a name in the scripts of a project and records it in the [refactorlog](refactorlog.md). `list` shows what is recorded, and `prune` removes it: see [Rename an object](../guides/renaming.md).

| Option | Commands | Meaning |
|---|---|---|
| `--project <path>` | all | The `.pgproj` file, or a build manifest |
| `--element <name>` | `rename` | What to rename: `app.orders`, `app.orders.total`, or with its [kind](refactorlog.md#kinds), `table:app.orders` |
| `--to <name>` | `rename` | The new name, or the new schema and the same name |
| `--no-propagate` | `rename` | Only records the rename |
| `--log <path>` | `rename` | The file to record it in. Needed when the project has several. Without any: `<name of the package>.refactorlog.json`, next to the project |
| `--before <yyyy-MM-dd>` | `prune` | Removes what was recorded before this day, in UTC |
| `--all` | `prune` | Removes everything |
| `--yes` | `prune` | Does not ask |

`rename` writes all files or none. When it cannot rename, the exit code is 1.
