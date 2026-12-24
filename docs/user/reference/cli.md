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
| 4 | The command could not work: wrong arguments, no connection, a file that cannot be written |

## compile

```
pgdt compile --manifest <path>
```

Checks a project and writes its [package](package-format.md). The [SDK](project-file.md) runs it when you build: you do not need it yourself.

## extract

```
pgdt extract --output <path> [--connection <string>] [--password-stdin] [--schemas <a,b>] [--exclude-schemas <a,b>]
```

Reads the structure of a database and writes it as a [package](package-format.md), without scripts. The package has the version of the server. The same structure on the same server gives the same bytes.

| Option | Meaning |
|---|---|
| `--output <path>` | The package to write. Its name without the extension is the name of the package |
| `--connection <string>` | The database. What it does not say comes from the environment: see [connecting to a database](../guides/connecting.md) |
| `--password-stdin` | Reads the password from the first line of the standard input |
| `--schemas <a,b>` | Only reads the objects of these schemas |
| `--exclude-schemas <a,b>` | Leaves out the objects of these schemas |

The package does not have:

- The schemas of PostgreSQL itself, and temporary objects.
- What belongs to an extension: only the extension is there, with its version and its schema. Extensions are always read, whatever the schemas that you choose.
- The objects that PGDT does not support yet. A warning says how many there are ([PGDT0014](../diagnostics/PGDT0014.md)), except for [a few things](../limitations.md#reading-a-database).

A schema whose name has a comma cannot be chosen with `--schemas` or `--exclude-schemas`.
